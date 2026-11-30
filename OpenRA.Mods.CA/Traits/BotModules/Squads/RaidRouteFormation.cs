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
using System.Numerics;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>One idle-pool unit the raid pick may peel: its actor id, build cost and movement speed (all read by the caller from the bot's own unit rules).</summary>
	public readonly record struct RaidPoolUnit(uint Id, int Value, int Speed);

	/// <summary>The numbers the formation rule reads (the played values of the learned keys of the design note, section 2.6). Ticks are world ticks, shares and exponents are x1000.</summary>
	public readonly record struct RaidFormationParams(int StartTick, int SquadSize, int ShareMilli, int MaxSquadsEarly, int SecondSquadTick, int SpeedCostExpMilli, int CooldownTicks);

	/// <summary>What the seat looks like now: the clock, the raid squads live, the value of the pool, the army and the raid pool.</summary>
	/// <param name="Tick">The world tick.</param>
	/// <param name="LiveSquads">The raid_route squads that currently have units.</param>
	/// <param name="LastEndTick">The tick the last raid squad was lost or returned (-1 = none yet).</param>
	/// <param name="FirstSquadValues">The values of the units now in the FIRST raid squad (join order); empty when no first squad is live.</param>
	/// <param name="RefillSquadCount">The unit count of the squad a refill would top up; <see cref="RaidRouteFormation.FormNew"/> (-1) = form a new squad.</param>
	/// <param name="RefillIsFirstSquad">For a refill: the squad being topped up is the first squad (its units count against the exemption).</param>
	/// <param name="PoolValue">V_pool: the value of every unit now in raid_route squads.</param>
	/// <param name="ArmyValue">V_army: the value of the idle pool the wave minimum counts, PLUS the raid pool (peeling never shrinks its own denominator).</param>
	public readonly record struct RaidFormationState(int Tick, int LiveSquads, int LastEndTick, IReadOnlyList<int> FirstSquadValues, int RefillSquadCount, bool RefillIsFirstSquad, long PoolValue, long ArmyValue);

	/// <summary>
	/// RAID-ROUTE-01 S2 (design note 2.2/2.6): who is peeled for a raid squad, and when. Pure integer rules over numbers the caller read from the bot's own units and clock: no simulation access, no random source, no
	/// clock of its own. The first squad of min(squad_size, 3) units is exempt from the value cap BY COUNT (Orchestrator ruling 2026-11-29), including the refill after a partial loss; every other unit, and every
	/// second squad, needs <see cref="RaidRouteCap.MayAddUnit"/>. Units are ranked by speed / cost^exp, exactly (no floating point), ties by unit id.
	/// </summary>
	public static class RaidRouteFormation
	{
		public const int FormNew = -1;

		/// <summary>The squads allowed at a time: <c>max_squads_early</c> until <c>second_squad_tick</c>, then at least two.</summary>
		public static int SquadsAllowed(in RaidFormationParams p, int tick) => tick < p.SecondSquadTick ? Math.Max(1, p.MaxSquadsEarly) : Math.Max(2, p.MaxSquadsEarly);

		/// <summary>
		/// True when pick score of <paramref name="a"/> beats <paramref name="b"/>: speed_a / cost_a^e > speed_b / cost_b^e with e = expMilli / 1000, decided exactly by integer powers
		/// (speed_a^(1000/g) * cost_b^(e/g) against speed_b^(1000/g) * cost_a^(e/g), g = gcd(1000, expMilli)). Equal scores fall to the lower unit id.
		/// </summary>
		public static bool Better(RaidPoolUnit a, RaidPoolUnit b, int expMilli)
		{
			Powers(expMilli, out var speedPower, out var costPower);
			return Better(a, b, speedPower, costPower);
		}

		// The integer powers of the exact comparison, once per call of Pick instead of once per comparison (Fable review 3891d101, nit 10).
		static void Powers(int expMilli, out int speedPower, out int costPower)
		{
			var e = Math.Clamp(expMilli, 0, 1000);
			var g = e == 0 ? 1000 : (int)BigInteger.GreatestCommonDivisor(1000, e);
			speedPower = 1000 / g;
			costPower = e / g;
		}

		static bool Better(RaidPoolUnit a, RaidPoolUnit b, int speedPower, int costPower)
		{
			var sa = Math.Max(1, a.Speed);
			var sb = Math.Max(1, b.Speed);
			var ca = Math.Max(1, a.Value);
			var cb = Math.Max(1, b.Value);
			var left = BigInteger.Pow(sa, speedPower) * BigInteger.Pow(cb, costPower);
			var right = BigInteger.Pow(sb, speedPower) * BigInteger.Pow(ca, costPower);
			var c = left.CompareTo(right);
			return c != 0 ? c > 0 : a.Id < b.Id;
		}

		/// <summary>
		/// The ids to peel from <paramref name="pool"/> now, best first; empty = nothing to do this pass. <see cref="RaidFormationState.RefillSquadCount"/> is -1 to form a new squad (needs the start tick, a free squad slot
		/// and the cooldown) or the unit count of a live squad to top up toward squad_size (a refill needs neither start nor cooldown: the squad exists). A unit the cap refuses stops the pick (units are taken in score order).
		/// </summary>
		public static IReadOnlyList<uint> Pick(in RaidFormationParams p, in RaidFormationState s, IReadOnlyList<RaidPoolUnit> pool)
		{
			var none = Array.Empty<uint>();
			if (pool == null || pool.Count == 0 || p.SquadSize <= 0)
				return none;

			var refill = s.RefillSquadCount != FormNew;
			if (!refill)
			{
				if (s.Tick < p.StartTick || s.LiveSquads >= SquadsAllowed(p, s.Tick))
					return none;

				if (s.LiveSquads == 0 && s.LastEndTick >= 0 && s.Tick - s.LastEndTick < p.CooldownTicks)
					return none;
			}

			var want = refill ? p.SquadSize - s.RefillSquadCount : p.SquadSize;
			if (want <= 0)
				return none;

			// The exemption belongs to the FIRST squad only: a new squad is the first one only when none is live; a refill says which squad it tops up.
			var exemptUnits = RaidRouteCap.ExemptUnits(p.SquadSize);
			var targetIsFirst = refill ? s.RefillIsFirstSquad : s.LiveSquads == 0;
			var inFirst = targetIsFirst ? (refill ? s.RefillSquadCount : 0) : exemptUnits;
			var exemptValue = RaidRouteCap.ExemptValue(s.FirstSquadValues, exemptUnits);

			// `p` is an `in` parameter and cannot be captured by the lambda below (CS1628): the powers are plain locals (Fable review 3891d101, blocking 1).
			Powers(p.SpeedCostExpMilli, out var speedPower, out var costPower);
			var ranked = new List<RaidPoolUnit>(pool);
			ranked.Sort((a, b) => a.Id == b.Id ? 0 : Better(a, b, speedPower, costPower) ? -1 : 1);

			var picked = new List<uint>();
			var pooled = s.PoolValue;
			foreach (var u in ranked)
			{
				if (picked.Count >= want)
					break;

				var value = Math.Max(0, u.Value);

				// The pool grows by exactly the exempt value of an exempt unit, so the inequality is unchanged by it (and no value bound applies).
				if (!RaidRouteCap.MayAddUnit(inFirst, exemptUnits, pooled, value, s.ArmyValue, exemptValue, p.ShareMilli))
					break;

				if (inFirst < exemptUnits)
					exemptValue += value;

				picked.Add(u.Id);
				pooled += value;
				if (targetIsFirst)
					inFirst++;
			}

			return picked;
		}
	}
}
