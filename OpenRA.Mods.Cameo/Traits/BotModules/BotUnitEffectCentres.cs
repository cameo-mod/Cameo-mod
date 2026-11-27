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
using System.Globalization;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// UNIT-EFFECT-01 learned centres (tools/ai/fit_unit_effect_centres.py), free of world state so tests drive it with an inline MiniYaml string. One table per own personality
	/// (Table@&lt;personality&gt;, Table@any as the fallback); each holds Global, Own@&lt;faction&gt;, Enemy@&lt;faction&gt; and Style@&lt;label&gt; maps of unit type to per-mille.
	/// The designer 4-value rule: centre = (G x F_own x E_eff x S_obs)^(1/4); a missing own or enemy value is the global value, a missing style value the 3-value result, a missing global 1000.
	/// </summary>
	public sealed class UnitEffectCentreTable
	{
		public const string Any = "any";

		sealed class Scopes
		{
			public readonly Dictionary<string, int> Global = new(StringComparer.Ordinal);
			public readonly Dictionary<string, Dictionary<string, int>> Own = new(StringComparer.Ordinal);
			public readonly Dictionary<string, Dictionary<string, int>> Enemy = new(StringComparer.Ordinal);
			public readonly Dictionary<string, Dictionary<string, int>> Style = new(StringComparer.Ordinal);
		}

		readonly Dictionary<string, Scopes> tables = new(StringComparer.Ordinal);

		public int TableCount => tables.Count;

		public static UnitEffectCentreTable Parse(IEnumerable<MiniYamlNode> nodes)
		{
			var result = new UnitEffectCentreTable();
			var root = nodes.FirstOrDefault(n => n.Key == "UnitEffectCentres");
			if (root == null)
				return result;

			foreach (var table in root.Value.Nodes.Where(n => n.Key.StartsWith("Table@", StringComparison.Ordinal)))
			{
				var scopes = new Scopes();
				foreach (var scope in table.Value.Nodes)
				{
					var split = scope.Key.IndexOf('@');
					var kind = split < 0 ? scope.Key : scope.Key[..split];
					var label = split < 0 ? "" : scope.Key[(split + 1)..];
					var map = kind switch
					{
						"Global" => scopes.Global,
						"Own" => Sub(scopes.Own, label),
						"Enemy" => Sub(scopes.Enemy, label),
						"Style" => Sub(scopes.Style, label),
						_ => null,
					};

					if (map == null || (kind != "Global" && label.Length == 0))
						continue;

					foreach (var t in scope.Value.Nodes)
						if (int.TryParse(t.Value.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
							map[t.Key] = Math.Clamp(v, 500, 2000);
				}

				result.tables[table.Key["Table@".Length..]] = scopes;
			}

			return result;
		}

		static Dictionary<string, int> Sub(Dictionary<string, Dictionary<string, int>> scope, string label)
		{
			if (!scope.TryGetValue(label, out var map))
				scope[label] = map = new Dictionary<string, int>(StringComparer.Ordinal);

			return map;
		}

		static int? Read(Dictionary<string, Dictionary<string, int>> scope, string label, string type) =>
			label != null && label.Length > 0 && scope.TryGetValue(label, out var map) && map.TryGetValue(type, out var v) ? v : null;

		/// <summary>The centre of <paramref name="type"/> for an own personality and faction against the enemy PLAYERS' public factions (one entry per player; "" = unknown),
		/// the main target's public faction (null or "" = none) and an observed style label (null until a classifier names one).</summary>
		public int Centre(string personality, string ownFaction, IReadOnlyList<string> enemyFactions, string mainTargetFaction, string style, string type)
		{
			if (!tables.TryGetValue(personality ?? Any, out var s) && !tables.TryGetValue(Any, out s))
				return UnitEffect.Neutral;

			var global = s.Global.TryGetValue(type, out var g) ? g : UnitEffect.Neutral;
			var enemies = new List<int>();
			if (enemyFactions != null)
				foreach (var f in enemyFactions)
					enemies.Add(Read(s.Enemy, f, type) ?? global);

			int? main = string.IsNullOrEmpty(mainTargetFaction) ? null : Read(s.Enemy, mainTargetFaction, type) ?? global;
			return UnitEffect.CentrePermille(global, Read(s.Own, ownFaction, type), UnitEffect.EnemyEffPermille(enemies, main), Read(s.Style, style, type));
		}
	}

	[TraitLocation(SystemActors.Player)]
	[Desc("UNIT-EFFECT-01: reads the learned unit-effect centres (DEV fits them between matches; release reads the committed snapshot) and serves them to the unit builder (IBotUnitEffectCentre).",
		"Only the enemy players' lobby-visible factions and the main target are read. No file = every centre is 1000 (neutral). The unit builder's UnitEffectEnabled row decides whether the centres are used.")]
	public class BotUnitEffectCentresInfo : ConditionalTraitInfo
	{
		[Desc("Mod-relative path of the centres file written by tools/ai/fit_unit_effect_centres.py. A bare path resolves inside the cameo package; an explicit 'package|path' is honoured.")]
		public readonly string CentresFile = "ai/learned/unit_effect_centres.yaml";

		public override object Create(ActorInitializer init) { return new BotUnitEffectCentres(init.Self, this); }
	}

	public class BotUnitEffectCentres : ConditionalTrait<BotUnitEffectCentresInfo>, IBotUnitEffectCentre
	{
		readonly World world;
		readonly OpenRA.Player player;
		UnitEffectCentreTable table;
		string[] enemyFactions;
		IBotMainTargetProvider[] mainTargets;

		public BotUnitEffectCentres(Actor self, BotUnitEffectCentresInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
		}

		UnitEffectCentreTable Table()
		{
			if (table != null)
				return table;

			table = new UnitEffectCentreTable();
			var fs = Game.ModData.DefaultFileSystem;
			var path = LearnedFilePath.Resolve(Info.CentresFile);
			if (!fs.Exists(path))
				return table;

			using (var stream = fs.Open(path))
				table = UnitEffectCentreTable.Parse(MiniYaml.FromStream(stream, Info.CentresFile));

			return table;
		}

		int IBotUnitEffectCentre.CentrePermille(string personality, string unitType)
		{
			if (IsTraitDisabled)
				return UnitEffect.Neutral;

			// the enemy players are fixed for the match (one entry per player: the team aggregate counts per player); the main target is read on every call
			enemyFactions ??= world.Players
				.Where(p => p != player && !p.NonCombatant && !p.Spectating && player.RelationshipWith(p) == PlayerRelationship.Enemy)
				.Select(BotFactionView.PublicFactionOf).ToArray();
			mainTargets ??= player.PlayerActor.TraitsImplementing<IBotMainTargetProvider>().ToArray();
			var main = mainTargets.Select(p => p.MainTarget).FirstOrDefault(t => t != null);

			// S_obs: no observed-style classifier is wired yet (B4 lands it), so the style value starts at the 3-value result and changes nothing
			return Table().Centre(string.IsNullOrEmpty(personality) ? UnitEffectCentreTable.Any : personality, BotFactionView.PublicFactionOf(player), enemyFactions,
				main == null ? null : BotFactionView.PublicFactionOf(main), null, unitType);
		}
	}
}
