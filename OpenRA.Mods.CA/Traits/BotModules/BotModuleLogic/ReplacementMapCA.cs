#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// PROD-TRANSFER-01 step 3: the bot's replacement map, built once from the rules (never per tick). For each unit or building that a
	/// Prerequisites token disables (!T or ~!T), its replacements are the declared ReplacedInQueue actors (authoritative; buildable ones
	/// win in ordinal order), else the single actor of the same queue that enables T. Ambiguous pairs without a declaration map to
	/// nothing. Research, Upgrades and Promotions items are upgrades and promotions, not actors being replaced: out of scope.
	/// Mirrors tools/ai/prod_swap_catalogue.py.
	/// </summary>
	public sealed class ReplacementMapCA
	{
		public sealed record Fact(string Name, HashSet<string> Queues, HashSet<string> Enables, HashSet<string> Disables, string[] Declared);

		static readonly HashSet<string> NonUnitQueues = new(StringComparer.Ordinal) { "Research", "Upgrades", "Promotions" };

		readonly Dictionary<string, string[]> replacements;

		ReplacementMapCA(Dictionary<string, string[]> replacements)
		{
			this.replacements = replacements;
		}

		/// <summary>The pure rule. Static for tests.</summary>
		public static ReplacementMapCA Build(IEnumerable<Fact> facts)
		{
			var info = new Dictionary<string, Fact>(StringComparer.Ordinal);
			foreach (var f in facts)
			{
				var queues = new HashSet<string>(f.Queues.Where(q => !NonUnitQueues.Contains(q)), StringComparer.Ordinal);
				if (queues.Count > 0)
					info[f.Name] = f with { Queues = queues };
			}

			var map = new Dictionary<string, string[]>(StringComparer.Ordinal);
			foreach (var f in info.Values.OrderBy(x => x.Name, StringComparer.Ordinal))
			{
				if (f.Disables.Count == 0)
					continue;

				var declared = f.Declared
					.Where(d => info.TryGetValue(d, out var g) && g.Queues.Overlaps(f.Queues))
					.OrderBy(d => d, StringComparer.Ordinal)
					.ToArray();
				if (declared.Length > 0)
				{
					map[f.Name] = declared;
					continue;
				}

				var candidates = info.Values
					.Where(g => g.Name != f.Name && g.Queues.Overlaps(f.Queues) && g.Enables.Overlaps(f.Disables))
					.Select(g => g.Name)
					.OrderBy(n => n, StringComparer.Ordinal)
					.ToArray();
				if (candidates.Length == 1)
					map[f.Name] = candidates;
			}

			return new ReplacementMapCA(map);
		}

		/// <summary>The facts of every buildable actor, read from the rules. Prefixes: ~ is optional, ! disables.</summary>
		public static IEnumerable<Fact> FactsFrom(IEnumerable<ActorInfo> actors)
		{
			foreach (var a in actors)
			{
				var buildable = a.TraitInfoOrDefault<BuildableInfo>();
				if (buildable == null)
					continue;

				var enables = new HashSet<string>(StringComparer.Ordinal);
				var disables = new HashSet<string>(StringComparer.Ordinal);
				foreach (var p in buildable.Prerequisites)
				{
					var bare = p.TrimStart('~');
					if (bare.StartsWith('!'))
						disables.Add(bare[1..]);
					else
						enables.Add(bare);
				}

				var declared = a.TraitInfoOrDefault<ReplacedInQueueInfo>()?.Actors.Select(d => d.ToLowerInvariant()).ToArray() ?? Array.Empty<string>();
				yield return new Fact(a.Name, new HashSet<string>(buildable.Queue, StringComparer.Ordinal), enables, disables, declared);
			}
		}

		// The static plan order is significant. Queue eligibility is still read at each roll.
		internal string[] MappedPlans(IEnumerable<string> planned) => planned.Where(replacements.ContainsKey).ToArray();

		/// <summary>
		/// The first buildable replacement of a planned type that is not buildable now (the target HandOver hands its share to), or null.
		/// The unit roll reads this view: it has no share table to hand over into, so it takes the hand-over as a fraction.
		/// </summary>
		public string FirstBuildableReplacement(string name, HashSet<string> buildable)
		{
			if (buildable.Contains(name) || !replacements.TryGetValue(name, out var targets))
				return null;

			return targets.FirstOrDefault(buildable.Contains);
		}

		/// <summary>
		/// A planned type that is not buildable now hands its share to its first buildable replacement: the replacement takes
		/// max(its own share, the planned share). Returns a new table; the input is never changed.
		/// </summary>
		public Dictionary<string, int> HandOver(IReadOnlyDictionary<string, int> shares, HashSet<string> buildable)
		{
			var result = shares.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
			foreach (var kv in shares.OrderBy(k => k.Key, StringComparer.Ordinal))
			{
				var target = FirstBuildableReplacement(kv.Key, buildable);
				if (target == null)
					continue;

				var own = shares.TryGetValue(target, out var ownShare) ? ownShare : 0;
				result[target] = Math.Max(own, kv.Value);
			}

			return result;
		}
	}
}
