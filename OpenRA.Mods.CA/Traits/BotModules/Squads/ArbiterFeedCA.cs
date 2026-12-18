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

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// ARBITER-FEED-01 (Orchestrator ruling 12-18 on PT1217; USER 12-18, binding: never take bad fights, out-produce the opponent, try not to lose units).
	/// The pure half of two rows. No world access, no RNG, no state; integer maths only.
	///  - R1 arb_feed_cover: the own-threat answer (P1) goes only when what it can send, together with the defence already at the spot, covers the observed attack at a
	///    margin that starts at the sizing margin and decays to a learned floor that is never below parity (100 percent of the open attack). A refusal keeps the units
	///    in the pool: it reserves nothing.
	///  - R2 arb_feed_bar_exit: ONE owner of the final team wave bar. The age-scaled bar (lp_age_min) is the starting point; the time exit replaces it once the no-order
	///    clock passes its onset; the value exit lowers it to the engage line over the remembered enemy estimate, never below the join floor.
	/// </summary>
	public static class ArbiterFeedCA
	{
		/// <summary>Parity: the cover test never asks for less than the whole open attack (permille of the open attack).</summary>
		public const int MinFloorMilli = 1000;

		public const int MaxFloorMilli = 4000;

		/// <summary>
		/// The margin, in percent of the open attack, the cover test asks <paramref name="sinceTicks"/> into a refusal episode: <paramref name="startPercent"/> (the sizing margin,
		/// clamped 100-400 like <see cref="DefendArbiterCA.Need"/>) falling linearly to the floor (<paramref name="floorMilli"/> / 10 percent, never below 100 = parity, never above
		/// the start) over <paramref name="decayTicks"/>, then flat. A decay of 0 or less is the floor at once.
		/// </summary>
		public static int MarginPercentAt(int startPercent, int floorMilli, int decayTicks, int sinceTicks)
		{
			var start = Math.Clamp(startPercent, 100, 400);
			var floor = Math.Clamp(Math.Clamp(floorMilli, MinFloorMilli, MaxFloorMilli) / 10, 100, start);
			if (decayTicks <= 0 || sinceTicks >= decayTicks)
				return floor;

			if (sinceTicks <= 0)
				return start;

			return start - (int)((long)(start - floor) * sinceTicks / decayTicks);
		}

		/// <summary>The answer is refused: a need exists and what could be sent is below it. A need of 0 (the defence there already covers the attack) never refuses.</summary>
		public static bool Refuses(long sendable, long need) => need > 0 && Math.Max(0, sendable) < need;

		/// <summary>
		/// The start tick of the refusal episode to use at <paramref name="now"/>: the open episode's start while its last refusal is no older than <paramref name="closeAfterTicks"/>,
		/// else <paramref name="now"/> (a new episode). One clock per seat; it is not keyed on the attack cell, so a raid that moves cell to cell does not restart it.
		/// </summary>
		public static int EpisodeStart(int since, int last, int now, int closeAfterTicks) =>
			since < 0 || last < 0 || now - last > Math.Max(1, closeAfterTicks) ? now : since;

		/// <summary>Why the final bar is what it is.</summary>
		[Flags]
		public enum BarWhy : byte
		{
			Age = 0,
			Time = 1,
			Value = 2
		}

		/// <summary>The inputs of <see cref="FinalBar"/>. Values are the tier bars and the age-scaled bars the caller already holds.</summary>
		public readonly record struct BarInput(
			int BaseUnits, int BaseValue,
			int AgeUnits, int AgeValue,
			int FloorUnits,
			int SinceOrderTicks, int OnsetTicks, int BarFloorMilli,
			bool EnemyKnown, long EnemyValue, int LineMilli);

		public readonly record struct BarResult(int Units, int Value, BarWhy Why);

		/// <summary>
		/// The one final wave bar. Precedence: (1) start from the age bar; (2) the time exit, once <c>SinceOrderTicks</c> passes <c>OnsetTicks</c>,
		/// REPLACES the age raise with the tier bar scaled linearly down to <c>BarFloorMilli</c> (100-1000 permille) over the next <c>OnsetTicks</c>; (3) the value exit, only
		/// when the remembered enemy estimate is known, lowers both bars to the engage line over the enemy (<c>EnemyValue x LineMilli / 1000</c>), units in proportion; (4)
		/// the join floor: never fewer than <c>FloorUnits</c> units (and the matching share of the tier value bar), never above the age bar. No tier limit (both base bars 0)
		/// returns the age bar unchanged.
		/// </summary>
		public static BarResult FinalBar(in BarInput i)
		{
			var units = i.AgeUnits;
			var value = i.AgeValue;
			var why = BarWhy.Age;
			if (i.BaseUnits <= 0 && i.BaseValue <= 0)
				return new BarResult(units, value, why);

			if (i.OnsetTicks > 0 && i.SinceOrderTicks > i.OnsetTicks)
			{
				var t = Math.Min(i.SinceOrderTicks - i.OnsetTicks, i.OnsetTicks);
				var floor = Math.Clamp(i.BarFloorMilli, 100, 1000);
				var factor = 1000 - (long)(1000 - floor) * t / i.OnsetTicks;
				units = Math.Min(units, (int)(((long)Math.Max(0, i.BaseUnits) * factor + 999) / 1000));
				value = Math.Min(value, (int)((long)Math.Max(0, i.BaseValue) * factor / 1000));
				why |= BarWhy.Time;
			}

			if (i.EnemyKnown && i.LineMilli > 0 && i.EnemyValue > 0)
			{
				var lineValue = (i.EnemyValue * i.LineMilli + 999) / 1000;
				if (lineValue < value)
				{
					units = value > 0 ? (int)Math.Min(units, ((long)units * lineValue + value - 1) / value) : units;
					value = (int)lineValue;
					why |= BarWhy.Value;
				}
			}

			var floorUnits = Math.Max(1, i.FloorUnits);
			var floorValue = i.BaseUnits > 0 ? (int)((long)Math.Max(0, i.BaseValue) * floorUnits / i.BaseUnits) : 0;
			units = Math.Min(i.AgeUnits, Math.Max(units, floorUnits));
			value = Math.Min(i.AgeValue, Math.Max(value, floorValue));
			return new BarResult(units, value, why);
		}
	}
}
