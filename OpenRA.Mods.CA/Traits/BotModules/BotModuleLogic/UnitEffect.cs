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
	/// cost, both in milli-credits and decayed lazily by q per 25 ticks in 16.16 fixed point; TotalD/TotalX are the undecayed sums of the match (DEV learning input only).</summary>
	public sealed class UnitEffectEvidence
	{
		public long D, X, TotalD, TotalX;
		public int LastTick;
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

		/// <summary>A positive roll fraction scaled by a per-mille multiplier, never below 1 (the build-everything floor still sees the type). Zero stays zero.</summary>
		public static int Scale(int fraction, int permille)
		{
			if (fraction <= 0)
				return fraction;

			return (int)Math.Max(1, (long)fraction * Math.Max(0, permille) / 1000);
		}

		/// <summary>The geometric mean of positive per-mille values, rounded; an empty list = 1000.</summary>
		public static int GeoMeanPermille(IReadOnlyList<int> values)
		{
			if (values == null || values.Count == 0)
				return Neutral;

			var sum = 0.0;
			foreach (var v in values)
				sum += Math.Log(Math.Max(1, v) / 1000.0);

			return (int)Math.Round(1000.0 * Math.Exp(sum / values.Count));
		}

		/// <summary>Team enemy value (designer rule 11-14): the geometric mean of the aggregate over every enemy PLAYER's faction value and the current main target's faction value.
		/// No main target = the aggregate. No enemy value at all = null (the matchup then starts from the global value).</summary>
		public static int? EnemyEffPermille(IReadOnlyList<int> enemyPlayerValues, int? mainTarget)
		{
			if (enemyPlayerValues == null || enemyPlayerValues.Count == 0)
				return mainTarget;

			var all = GeoMeanPermille(enemyPlayerValues);
			return mainTarget is int m ? GeoMeanPermille(new[] { all, m }) : all;
		}

		/// <summary>The learned centre C_t (designer 4-value rule 11-19): (G x F_own x E_eff x S_obs)^(1/4). A missing own or enemy value starts at the global value; a missing
		/// observed-style value starts at the 3-value result (G x F_own x E_eff)^(1/3), so it changes nothing until learned.</summary>
		public static int CentrePermille(int global, int? own, int? enemyEff, int? style)
		{
			var f = own ?? global;
			var e = enemyEff ?? global;
			var three = GeoMeanPermille(new[] { global, f, e });
			return GeoMeanPermille(new[] { global, f, e, style ?? three });
		}
	}
}
