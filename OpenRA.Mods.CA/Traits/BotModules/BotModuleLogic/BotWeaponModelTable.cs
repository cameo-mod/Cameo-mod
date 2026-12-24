#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// Per-Ruleset effective-weapon-model table. Builds the MiniYaml mirror
	/// (manifest rules + weapons) lazily, measures the corpus (armor census,
	/// shield share, median weapon range) and memoises one BotWeaponModel per
	/// weapon name. The classic predictor path never touches this — the table
	/// is only constructed when a caller opts into the effective model.
	/// </summary>
	public sealed class BotWeaponModelTable
	{
		static readonly ConditionalWeakTable<Ruleset, Holder> Tables = new();

		sealed class Holder
		{
			public BotWeaponModelTable Table;
		}

		readonly MiniYamlMirrorRuleset rs;
		readonly Dictionary<string, BotWeaponModel> cache = new(StringComparer.OrdinalIgnoreCase);

		public BotTargetModel Target { get; }

		/// <summary>False when the manifest could not be located (packaged install,
		/// exotic host). Compute returns null for everything; callers fall back to
		/// classic numbers.</summary>
		public bool Available => rs != null;

		BotWeaponModelTable(MiniYamlMirrorRuleset ruleset, BotCensus census)
		{
			rs = ruleset;
			if (rs != null)
				Target = new BotTargetModel(rs, census);
		}

		public static readonly BotWeaponModelTable Unavailable = new(null, null);

		/// <summary>Build a table straight from the manifest file lists and a census
		/// (test path — no engine Ruleset required).</summary>
		public static BotWeaponModelTable FromFiles(IEnumerable<string> weaponsYamlPaths, IEnumerable<string> rulesYamlPaths, BotCensus census)
		{
			return new BotWeaponModelTable(new MiniYamlMirrorRuleset(
				rulesYamlPaths.Select(MiniYamlMirror.LoadFile),
				weaponsYamlPaths.Select(MiniYamlMirror.LoadFile)), census);
		}

		/// <summary>The table for one engine Ruleset, built lazily on first request.
		/// Returns BotWeaponModelTable.Unavailable when the repo manifest cannot be
		/// located — flag-on consumers must then fall back to classic numbers.</summary>
		public static BotWeaponModelTable Get(Ruleset rules)
		{
			if (rules == null)
				return Unavailable;
			return Tables.GetValue(rules, _ => new Holder { Table = BuildForCurrentMod(rules) }).Table;
		}

		static BotWeaponModelTable BuildForCurrentMod(Ruleset rules)
		{
			// CENSUS-ONE-SOURCE-01 S3: the generated census is the only source of census values. It is read
			// through the mod file system and sits outside the try below, so the Unavailable fallback cannot
			// swallow a DEV failure. DEV fails hard when the file is missing, stale or malformed; a release
			// build uses neutral values and writes one warning.
			// A world trait that changes the numbers names the census that belongs to them.
			var censusPath = rules.Actors.TryGetValue("world", out var world)
				? world.TraitInfos<IBotCensusSourceInfo>().FirstOrDefault()?.BotCensusPath ?? BotCensusFile.ModPath
				: BotCensusFile.ModPath;
			var modFileSystem = Game.ModData?.DefaultFileSystem;
			var load = BotCensusFile.Load(
				p => modFileSystem != null && modFileSystem.Exists(p),
				p => modFileSystem.Open(p),
				censusPath);
#if CAMEO_DEV_LOGGING
			var census = BotCensusFile.Require(load, strict: true);
#else
			var census = BotCensusFile.Require(load, strict: false);
#endif
			try
			{
				var modId = "cameo";
				try
				{
					var id = Game.ModData?.Manifest?.Id;
					if (!string.IsNullOrEmpty(id))
						modId = id;
				}
				catch
				{
					// Game.ModData may be null in exotic hosts; default to cameo.
				}

				var root = FindRepoRoot(modId);
				if (root == null)
					return Unavailable;
				var table = new BotWeaponModelTable(MiniYamlMirrorRuleset.FromRepo(root, modId), census);
#if CAMEO_DEV_LOGGING
				// DEV drift check: the file against the ruleset scan, one log row per difference.
				BotCensusFile.LogDifferences(census, table.Target.ScanCensus());
#endif
				return table;
			}
			catch (Exception e)
			{
				Log.Write("debug", $"BotWeaponModelTable: manifest build failed: {e.Message}");
				return Unavailable;
			}
		}

		/// <summary>Walk up from the executable / working directory for
		/// mods/&lt;modId&gt;/mod.yaml — the dev-worktree layout the mirror needs.</summary>
		static string FindRepoRoot(string modId)
		{
			var bases = new[]
			{
				AppDomain.CurrentDomain.BaseDirectory,
				Directory.GetCurrentDirectory()
			};

			foreach (var start in bases)
			{
				if (string.IsNullOrEmpty(start))
					continue;
				var dir = new DirectoryInfo(start);
				for (var i = 0; i < 12 && dir != null; i++, dir = dir.Parent)
					if (File.Exists(Path.Combine(dir.FullName, "mods", modId, "mod.yaml")))
						return dir.FullName;
			}

			return null;
		}

		/// <summary>The per-weapon model record — same numbers the Python pipeline
		/// writes into docs/balance/derived. Null when the weapon is unresolvable
		/// or the table is unavailable.</summary>
		public BotWeaponModel Compute(string weaponName)
		{
			if (rs == null || weaponName == null)
				return null;
			if (cache.TryGetValue(weaponName, out var cached))
				return cached;

			BotWeaponModel model;
			try
			{
				model = BotWeaponModel.Compute(rs, Target, Target.MedianWeaponRange, weaponName);
			}
			catch (Exception e)
			{
				// A weapon the model rejects (the Python pipeline would have raised and
				// dropped it too) degrades to "unmodelled": the predictor's classic path
				// must never die inside a bot tick on one malformed yaml field.
				model = new BotWeaponModel
				{
					Weapon = weaponName,
					IsModelled = false,
					ModelLimitations = new[] { $"model_error:{e.GetType().Name}" },
				};
			}

			cache[weaponName] = model;
			return model;
		}

		/// <summary>
		/// LAG-RCA-02: the load-time part of the effective model. Runs the corpus scans of <see cref="BotTargetModel.WarmUp"/>, then
		/// models every named weapon once (memoised). Afterwards <see cref="Compute"/> of those weapons is a dictionary read.
		/// Returns the number of weapons modelled now. No-op on <see cref="Unavailable"/>.
		/// </summary>
		public int WarmUp(IEnumerable<string> weaponNames)
		{
			if (rs == null)
				return 0;

			// Fable N1 (82B4BE4B): a corpus scan that throws must not stop the load. The scan then runs (and throws) lazily on the
			// first Compute, which already degrades that weapon to "unmodelled", as before the warm-up.
			try
			{
				Target.WarmUp();
			}
			catch (Exception e)
			{
				Log.Write("debug", $"BotWeaponModelTable: corpus warm-up failed: {e.Message}");
			}

			var built = 0;
			foreach (var name in weaponNames)
			{
				if (name == null || cache.ContainsKey(name))
					continue;

				Compute(name);
				built++;
			}

			return built;
		}

		/// <summary>The actor's charge-up record (extract_stats.charge_up), or null.</summary>
		public BotChargeUp ChargeUpFor(string actorName)
		{
			if (rs == null || actorName == null)
				return null;
			var resolved = rs.Resolve(actorName);
			return resolved == null ? null : BotChargeUp.For(resolved);
		}
	}
}
