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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>UNIT-EFFECT-01: what one own armament of a unit type does to a target, read from the rules (its weapon's damage warheads).</summary>
	public readonly record struct ArmamentFact(bool DealsDamage, bool Heals);

	/// <summary>UNIT-EFFECT-01 (user ruling 11-26, BINDING): which unit types the effectiveness score may value at all. Damage can never value a unit whose job is not damage,
	/// so a type with no damaging own armament (transports, harvesters, MCVs, engineers, spies, mine layers ...) is never scored and keeps a neutral 1.0.
	/// A heal or repair armament excludes the type by default. A carrier whose cargo fires through it (a garrison/fire-port attack) is unscored, because the engine
	/// attributes cargo fire to the carrier and the two cannot be told apart. The set is derived from the rules, never from a hand list.</summary>
	public static class UnitEffectScope
	{
		public static bool Scored(IReadOnlyList<ArmamentFact> facts, bool cargoFire, bool scoreHealers)
		{
			if (cargoFire || facts == null)
				return false;

			var damages = false;
			var heals = false;
			foreach (var f in facts)
			{
				damages |= f.DealsDamage;
				heals |= f.Heals;
			}

			return damages && (scoreHealers || !heals);
		}
	}

	/// <summary>UNIT-EFFECT-01 evidence of one own unit type in this match (design UNIT_EFFECT_01_DESIGN.md 4b66333a section 2 and 3). D = credited damage value, X = exposed own
	/// cost, both in milli-credits and decayed lazily by q per 25 ticks in 16.16 fixed point; TotalD/TotalX are the undecayed sums of the match and TotalN the number of exposures (one instance in one 250-tick window), the DEV learning input only.</summary>
	public sealed class UnitEffectEvidence
	{
		public long D, X, TotalD, TotalX;
		public int LastTick, TotalN;
#if CAMEO_DEV_LOGGING
		public long LostMilli;
#endif
	}

	/// <summary>UNIT-EFFECT-01 maths: pure functions, no world access.</summary>
	public static class UnitEffect
	{
		public const int StepTicks = 25;
		public const int MaxSteps = 2048;
		public const int Neutral = 1000;

		/// <summary>QPow[k] = round(65536 x q^k) for k = 0..MaxSteps, q = decayPermille / 1000. Beyond MaxSteps steps of silence the evidence is gone (0).</summary>
		public static int[] QPowTable(int decayPermille)
		{
			var q = Math.Clamp(decayPermille, 0, 1000) / 1000.0;
			var t = new int[MaxSteps + 1];
			for (var k = 0; k <= MaxSteps; k++)
				t[k] = (int)Math.Round(65536.0 * Math.Pow(q, k));

			return t;
		}

		/// <summary>Brings the evidence to tick <paramref name="now"/>: k = whole 25-tick steps since LastTick; D and X are multiplied by QPow[k] (16.16), and LastTick advances by 25 x k,
		/// so the residual age stays and how often it is read does not change the result. A read in a tick already read applies k = 0.</summary>
		public static void Decay(UnitEffectEvidence e, int now, int[] qPow)
		{
			var k = (now - e.LastTick) / StepTicks;
			if (k <= 0)
				return;

			var f = k > MaxSteps ? 0 : qPow[k];
			e.D = e.D * f >> 16;
			e.X = e.X * f >> 16;
			e.LastTick += StepTicks * k;
		}

		/// <summary>Damage value of one hit in milli-credits: the HP actually removed x the victim's cost / its MaxHP (the XP basis).</summary>
		public static long DamageValueMilli(int removed, int victimCost, int victimMaxHp)
		{
			if (removed <= 0 || victimCost <= 0 || victimMaxHp <= 0)
				return 0;

			return (long)removed * victimCost * 1000 / victimMaxHp;
		}

		/// <summary>The HP a hit removed. The engine reports the damage before the clamp to 0, so on the killing hit (hpAfter = 0) the credit is capped by the victim's HP after this
		/// bot's previous hit (<paramref name="hpBefore"/>, or MaxHP without one): no overkill, no kill damage counted twice.</summary>
		public static int Removed(int damage, int hpAfter, int? hpBefore, int maxHp)
		{
			if (damage <= 0)
				return 0;

			return hpAfter > 0 ? damage : Math.Min(damage, Math.Max(0, hpBefore ?? maxHp));
		}

		/// <summary>The factor F_t in per-mille: z = clamp((D/X) / (sumD/sumX), 0.25, 4), w = X / (X + K), F = clamp(1 + g x w x (z - 1), min, max). No evidence = 1000.</summary>
		public static int FactorPermille(long d, long x, long sumD, long sumX, int gainPct, long pseudoCostMilli, int minPct, int maxPct)
		{
			if (x <= 0 || sumD <= 0 || sumX <= 0)
				return Neutral;

			var reference = (double)sumD / sumX;
			var z = Math.Clamp((double)d / x / reference, 0.25, 4.0);
			var w = (double)x / (x + Math.Max(1, pseudoCostMilli));
			var f = 1.0 + gainPct / 100.0 * w * (z - 1.0);
			f = Math.Clamp(f, minPct / 100.0, maxPct / 100.0);
			return (int)Math.Round(f * 1000.0);
		}

		public readonly record struct Repeat(int Delta, long Grade);

		public static Repeat RepeatTerm(long damage, long exposure, long roleDamage, long roleExposure, long pseudoCost,
			int factor, int centre, long grade, bool protect)
		{
			if (exposure <= 0 || roleExposure <= 0)
				return default;

			var delta = (int)Math.Clamp((long)factor * centre / Neutral - Neutral, -Neutral, Neutral);
			if (delta > 0 && damage > exposure && roleDamage > roleExposure)
				return new Repeat(delta, grade);

			if (delta < 0 && !protect && damage < exposure && roleDamage < roleExposure && roleExposure >= pseudoCost)
				return new Repeat(delta, grade);

			return default;
		}

		// In place on the arbiter's fresh array. Every recipient must counter at least as well as every donor.
		public static double[] Redistribute(double[] weights, Repeat[] terms, double floor)
		{
			var lowest = long.MaxValue;
			foreach (var term in terms)
				if (term.Delta > 0)
					lowest = Math.Min(lowest, term.Grade);

			var changes = new double[weights.Length];
			double room = 0, available = 0;
			for (var i = 0; i < weights.Length; i++)
			{
				var change = weights[i] * terms[i].Delta / Neutral;
				if (change > 0)
				{
					changes[i] = Math.Min(change, Math.Max(0, UnitRoll.WeightCap - weights[i]));
					room += changes[i];
				}
				else if (change < 0 && terms[i].Grade <= lowest)
				{
					changes[i] = Math.Max(change, Math.Min(0, floor - weights[i]));
					available -= changes[i];
				}
			}

			var transfer = Math.Min(room, available);
			if (transfer > 0)
			{
				for (var i = 0; i < weights.Length; i++)
					weights[i] += changes[i] * (transfer / (changes[i] > 0 ? room : available));
			}

			return weights;
		}

		/// <summary>A positive roll fraction scaled by a per-mille multiplier, never below 1 (the build-everything floor still sees the type). Zero stays zero.</summary>
		public static int Scale(int fraction, int permille)
		{
			if (fraction <= 0)
				return fraction;

			return (int)Math.Max(1, (long)fraction * Math.Max(0, permille) / 1000);
		}
	}
}
