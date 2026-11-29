#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>The eighteen learned numbers of the small-squad raid (RAID-ROUTE-01 design note, section 2.6).</summary>
	public enum RaidRouteKey
	{
		StartTick,
		SquadSize,
		ValueShare,
		MaxSquadsEarly,
		SecondSquadTick,
		SpeedCostExp,
		PThreat,
		POpen,
		PUnknown,
		EdgeBand,
		TargetWHarvester,
		TargetWPower,
		TripBudget,
		RetreatRatio,
		LossWindowPct,
		CooldownTicks,
		RefreshTicks,
		GridTicks,
	}

	/// <summary>
	/// One key's declaration. Every number is in milli-units (value x 1000); the clamp is hard (applied after the aggregate and after every step). <see cref="Integer"/> keys play whole numbers and are
	/// perturbed by +-1 in training; the others by +-10 percent. <see cref="QuantumMilli"/> is the resolution of the PLAYED value (whole ticks/cells/percent/units = 1000, fractions = 10).
	/// </summary>
	public readonly record struct RaidRouteKeySpec(RaidRouteKey Key, string Id, string Unit, int PriorMilli, int MinMilli, int MaxMilli, int QuantumMilli, bool Integer);

	/// <summary>
	/// The declared parameters of the eighteen keys and the read side. Pure: no simulation access, no random source, no clock. Normal play reads the last accepted snapshot; an official build never trains (DEV only);
	/// until a snapshot is wired (S4) the source is the yaml prior (<see cref="RaidRouteKeys.Prior"/>).
	/// </summary>
	public static class RaidRouteKeys
	{
		public const int Milli = 1000;

		/// <summary>The stored floor of a learned value (0.05): the geometric mean needs strictly positive inputs, so a LEARNED aggregate can never be below it. A zero prior (retreat_ratio 0) is a yaml-only setting.</summary>
		public const int StoredFloorMilli = 50;

		public static readonly IReadOnlyList<RaidRouteKeySpec> All = new[]
		{
			new RaidRouteKeySpec(RaidRouteKey.StartTick, "raid_route.start_tick", "ticks", 3000 * Milli, 1500 * Milli, 9000 * Milli, Milli, false),
			new RaidRouteKeySpec(RaidRouteKey.SquadSize, "raid_route.squad_size", "units", 3 * Milli, 2 * Milli, 6 * Milli, Milli, true),
			new RaidRouteKeySpec(RaidRouteKey.ValueShare, "raid_route.value_share", "fraction", 150, 50, 300, 10, false),
			new RaidRouteKeySpec(RaidRouteKey.MaxSquadsEarly, "raid_route.max_squads_early", "squads", 1 * Milli, 1 * Milli, 2 * Milli, Milli, true),
			new RaidRouteKeySpec(RaidRouteKey.SecondSquadTick, "raid_route.second_squad_tick", "ticks", 9000 * Milli, 6000 * Milli, 18000 * Milli, Milli, false),
			new RaidRouteKeySpec(RaidRouteKey.SpeedCostExp, "raid_route.speed_cost_exp", "exponent", 500, 50, 1000, 10, false),
			new RaidRouteKeySpec(RaidRouteKey.PThreat, "raid_route.p_threat", "step costs", 3000, 500, 12000, 10, false),
			new RaidRouteKeySpec(RaidRouteKey.POpen, "raid_route.p_open", "step costs", 300, 50, 1000, 10, false),
			new RaidRouteKeySpec(RaidRouteKey.PUnknown, "raid_route.p_unknown", "step costs", 200, 50, 1000, 10, false),
			new RaidRouteKeySpec(RaidRouteKey.EdgeBand, "raid_route.edge_band", "cells", 6 * Milli, 3 * Milli, 12 * Milli, Milli, true),
			new RaidRouteKeySpec(RaidRouteKey.TargetWHarvester, "raid_route.target_w_harvester", "weight", 1000, 200, 2000, 10, false),
			new RaidRouteKeySpec(RaidRouteKey.TargetWPower, "raid_route.target_w_power", "weight", 700, 200, 2000, 10, false),
			new RaidRouteKeySpec(RaidRouteKey.TripBudget, "raid_route.trip_budget", "ratio", 2000, 1200, 4000, 10, false),
			new RaidRouteKeySpec(RaidRouteKey.RetreatRatio, "raid_route.retreat_ratio", "ratio", 1000, 0, 3000, 10, false),
			new RaidRouteKeySpec(RaidRouteKey.LossWindowPct, "raid_route.loss_window_pct", "percent", 40 * Milli, 20 * Milli, 80 * Milli, Milli, false),
			new RaidRouteKeySpec(RaidRouteKey.CooldownTicks, "raid_route.cooldown_ticks", "ticks", 1500 * Milli, 500 * Milli, 6000 * Milli, Milli, false),
			new RaidRouteKeySpec(RaidRouteKey.RefreshTicks, "raid_route.refresh_ticks", "ticks", 125 * Milli, 50 * Milli, 500 * Milli, Milli, false),
			new RaidRouteKeySpec(RaidRouteKey.GridTicks, "raid_route.grid_ticks", "ticks", 250 * Milli, 100 * Milli, 1000 * Milli, Milli, false),
		};

		public static RaidRouteKeySpec Spec(RaidRouteKey key) => All[(int)key];

		/// <summary>The yaml prior of the key, in milli-units.</summary>
		public static int Prior(RaidRouteKey key) => Spec(key).PriorMilli;

		/// <summary>A value in milli-units clamped to the key's clamp.</summary>
		public static int ClampMilli(RaidRouteKey key, long milli)
		{
			var spec = Spec(key);
			return (int)Math.Clamp(milli, spec.MinMilli, spec.MaxMilli);
		}

		/// <summary>The lower bound a LEARNED value can take: the clamp minimum, but never below the stored floor.</summary>
		public static int LearnedMinMilli(RaidRouteKey key) => Math.Max(Spec(key).MinMilli, StoredFloorMilli);

		/// <summary>The PLAYED value in milli-units: clamped, then rounded to the key's quantum (half up).</summary>
		public static int PlayedMilli(RaidRouteKey key, long milli)
		{
			var spec = Spec(key);
			var clamped = ClampMilli(key, milli);
			var q = Math.Max(1, spec.QuantumMilli);
			var rounded = (((long)clamped + (q / 2)) / q) * q;
			return (int)Math.Clamp(rounded, spec.MinMilli, spec.MaxMilli);
		}

		/// <summary>The PLAYED value in whole units for the keys that are whole numbers (ticks, cells, percent, units); fractions read through <see cref="PlayedMilli"/>.</summary>
		public static int PlayedUnits(RaidRouteKey key, long milli) => (PlayedMilli(key, milli) + (Milli / 2)) / Milli;
	}
}
