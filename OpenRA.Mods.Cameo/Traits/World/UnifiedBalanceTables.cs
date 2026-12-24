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

using System.Collections.Generic;
using OpenRA.GameRules;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[TraitLocation(SystemActors.World)]
	[Desc("Turns the unified balance damage tables on. Without this trait damage is the old armor lookup.")]
	public class UnifiedBalanceTablesInfo : TraitInfo, IRulesetLoaded, IBotCensusSourceInfo
	{
		[FieldLoader.Require]
		[Desc("The table file, in the mod's file system.")]
		public readonly string Table = null;

		[Desc("Optional: the first 8 hex digits of the SHA1 of the table file, line endings ignored. The rules do not load when the file differs.")]
		public readonly string Checksum = null;

		[Desc("The bots' census that was generated with these numbers. Without this trait they read the one generated without them.")]
		public readonly string BotCensus = "cameo|ai/derived/target_model_unified_balance.yaml";

		[Desc("Write every different hit, and every hit the tables do not cover, to unifiedbalance.log.")]
		public readonly bool Trace = false;

		public UnifiedBalanceTable Data { get; private set; }

		string IBotCensusSourceInfo.BotCensusPath => BotCensus;

		public void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			Data = UnifiedBalanceTable.Load(Table, Checksum);
		}

		public override object Create(ActorInitializer init) { return new UnifiedBalanceTables(this); }
	}

	/// <summary>The tables in one world, with what is left of each impact's fixed reduction during the current tick.</summary>
	public class UnifiedBalanceTables
	{
		public readonly UnifiedBalanceTablesInfo Info;

		readonly Dictionary<(uint, uint, WeaponInfo, WPos), (int Left, object First, bool FirstHalf)> fixedLeft = [];
		readonly HashSet<string> traced = [];
		int tick = -1;

		public UnifiedBalanceTables(UnifiedBalanceTablesInfo info)
		{
			Info = info;
			if (!info.Trace)
				return;

			Log.AddChannel("unifiedbalance", "unifiedbalance.log");
			Log.Write("unifiedbalance", $"on: {info.Data.Units.Count} units, {info.Data.Weapons.Count} weapons, table {info.Data.Checksum}");
		}

		/// <summary>A warhead hits a victim once per impact. When the warhead that opened an impact comes again for the same key,
		/// it belongs to another shot, and that shot has its whole fixed reduction to lose.</summary>
		public int FixedLeft(int worldTick, (uint, uint, WeaponInfo, WPos) impact, object warhead, bool half, int whole)
		{
			if (worldTick != tick)
			{
				tick = worldTick;
				fixedLeft.Clear();
			}

			if (fixedLeft.TryGetValue(impact, out var open) && (!ReferenceEquals(open.First, warhead) || open.FirstHalf != half))
				return open.Left;

			fixedLeft[impact] = (whole, warhead, half);
			return whole;
		}

		public void SetFixedLeft((uint, uint, WeaponInfo, WPos) impact, int left)
		{
			var open = fixedLeft[impact];
			fixedLeft[impact] = (left, open.First, open.FirstHalf);
		}

		public void TraceMissing(Actor firedBy, string weapon, Actor victim)
		{
			if (!Info.Trace || traced.Count >= 20000)
				return;

			var key = $"{firedBy.Info.Name} {weapon} on {victim.Info.Name}";
			if (traced.Add(key))
				Log.Write("unifiedbalance", "not in the table: " + key);
		}

		public void TraceHit(Actor firedBy, string weapon, Actor victim, int damage, long percent, int left, int result)
		{
			if (Info.Trace && traced.Count < 20000 && traced.Add($"{firedBy.Info.Name}|{weapon}|{victim.Info.Name}|{damage}|{left}"))
				Log.Write("unifiedbalance", $"HIT|{firedBy.Info.Name}|{weapon}|{victim.Info.Name}|{damage}|{percent}|{left}|{result}");
		}
	}
}
