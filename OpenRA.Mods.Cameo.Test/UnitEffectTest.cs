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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// UNIT-FOCUS-01 reuses UnitEffect's damage per exposed cost and learned centre on repeats only.
	/// </summary>
	[TestFixture]
	public class UnitEffectTest
	{
		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		static ArmamentFact Gun => new(true, false);
		static ArmamentFact Heal => new(false, true);
		static ArmamentFact Nothing => new(false, false);

		[Test]
		public void OnlyTypesWithADamagingOwnArmamentAndNoHealAreScored()
		{
			Assert.That(UnitEffectScope.Scored(Array.Empty<ArmamentFact>(), false, false), Is.False, "no armament (transport, harvester, MCV, engineer, spy)");
			Assert.That(UnitEffectScope.Scored(new[] { Gun }, false, false), Is.True, "one damaging armament");
			Assert.That(UnitEffectScope.Scored(new[] { Heal }, false, false), Is.False, "heal or repair only (medic, mechanic)");
			Assert.That(UnitEffectScope.Scored(new[] { Gun, Heal }, false, false), Is.False, "damaging + heal: unscored by default");
			Assert.That(UnitEffectScope.Scored(new[] { Gun, Heal }, false, true), Is.True, "... and scored with UnitEffectScoreHealers");
			Assert.That(UnitEffectScope.Scored(new[] { Nothing }, false, false), Is.False, "a zero-damage armament only (mine layer deploy, smoke)");
			Assert.That(UnitEffectScope.Scored(new[] { Gun }, true, false), Is.False, "a cargo-fire carrier: own and cargo damage cannot be told apart");
			Assert.That(UnitEffectScope.Scored(new[] { Gun, Nothing }, false, false), Is.True, "an armed transport without a cargo-fire attack is scored on its own weapon");
			Assert.That(UnitEffectScope.Scored(null, false, false), Is.False);
		}

		[Test]
		public void TheDecayIsLazyAndReadingDoesNotChangeIt()
		{
			var q = UnitEffect.QPowTable(990);
			Assert.That(q[0], Is.EqualTo(65536));
			Assert.That(q.Length, Is.EqualTo(UnitEffect.MaxSteps + 1));

			var lazy = new UnitEffectEvidence { D = 1_000_000_000, X = 500_000_000, LastTick = 0 };
			var eager = new UnitEffectEvidence { D = 1_000_000_000, X = 500_000_000, LastTick = 0 };
			var reread = new UnitEffectEvidence { D = 1_000_000_000, X = 500_000_000, LastTick = 0 };
			for (var t = 1; t <= 500 * UnitEffect.StepTicks; t++)
			{
				if (t % UnitEffect.StepTicks == 0)
					UnitEffect.Decay(eager, t, q);

				if (t % 7 == 0)
					UnitEffect.Decay(reread, t, q);
			}

			UnitEffect.Decay(lazy, 500 * UnitEffect.StepTicks, q);
			UnitEffect.Decay(reread, 500 * UnitEffect.StepTicks, q);
			var exact = 1_000_000_000 * Math.Pow(0.99, 500);
			Assert.That((double)lazy.D, Is.EqualTo(exact).Within(exact * 0.002), "one lazy read = q^k in one multiply (16.16 table)");
			Assert.That(reread.LastTick, Is.EqualTo(500 * UnitEffect.StepTicks), "the residual age is kept: odd read ticks never lose a step");
			Assert.That((double)reread.D, Is.EqualTo((double)eager.D).Within(exact * 0.01), "how often it is read does not change the result beyond fixed-point rounding");
			Assert.That((double)eager.D, Is.EqualTo(exact).Within(exact * 0.01), "eager 16.16 steps stay close to the exact value");

			var once = new UnitEffectEvidence { D = 1000, X = 1000, LastTick = 0 };
			UnitEffect.Decay(once, 30, q);
			UnitEffect.Decay(once, 30, q);
			UnitEffect.Decay(once, 49, q);
			Assert.That(once.LastTick, Is.EqualTo(25), "repeated reads in one step decay once");
			Assert.That(once.D, Is.EqualTo(1000L * q[1] >> 16));

			var silent = new UnitEffectEvidence { D = 1000, X = 1000, LastTick = 0 };
			UnitEffect.Decay(silent, (UnitEffect.MaxSteps + 1) * UnitEffect.StepTicks, q);
			Assert.That(silent.D, Is.Zero, "more than MaxSteps steps of silence: the evidence is gone");
		}

		[Test]
		public void TheKillingHitIsCappedByTheHpThisBotLastSaw()
		{
			Assert.That(UnitEffect.Removed(300, 200, null, 1000), Is.EqualTo(300), "alive after the hit: the damage was removed in full");
			Assert.That(UnitEffect.Removed(300, 0, 120, 1000), Is.EqualTo(120), "overkill: capped by the HP after this bot's previous hit");
			Assert.That(UnitEffect.Removed(300, 0, null, 200), Is.EqualTo(200), "no previous hit: capped by MaxHP");
			Assert.That(UnitEffect.Removed(-50, 100, null, 200), Is.Zero, "healing is never credited");
			Assert.That(UnitEffect.DamageValueMilli(100, 800, 400), Is.EqualTo(200_000), "a quarter of an 800-credit unit = 200 credits");
			Assert.That(UnitEffect.DamageValueMilli(100, 0, 400), Is.Zero, "no Valued cost = no value");
		}

		[Test]
		public void TheFactorIsNeutralWithoutEvidenceAndBoundedWithIt()
		{
			Assert.That(UnitEffect.FactorPermille(0, 0, 0, 0, 200, 4_000_000, 50, 200), Is.EqualTo(1000));
			Assert.That(UnitEffect.FactorPermille(5, 0, 10, 10, 200, 4_000_000, 50, 200), Is.EqualTo(1000), "no exposure of this type");

			// 2x the bot's average with X = K: w = 0.5, F = 1 + 2 x 0.5 x 1 = 2.0
			Assert.That(UnitEffect.FactorPermille(8_000_000, 4_000_000, 12_000_000, 12_000_000, 200, 4_000_000, 50, 200), Is.EqualTo(2000));
			Assert.That(UnitEffect.FactorPermille(1_000_000, 4_000_000, 12_000_000, 12_000_000, 200, 4_000_000, 50, 200), Is.EqualTo(500), "a weak type hits the low clamp");
			Assert.That(UnitEffect.FactorPermille(8_000_000, 4_000_000, 12_000_000, 12_000_000, 100, 4_000_000, 75, 125), Is.EqualTo(1250), "the conservative A/B arm");

			// two-way decay to 1: D and X decay together, r keeps its value, w shrinks
			var strong = UnitEffect.FactorPermille(8_000_000, 4_000_000, 12_000_000, 12_000_000, 100, 4_000_000, 50, 200);
			var faded = UnitEffect.FactorPermille(80_000, 40_000, 120_000, 120_000, 100, 4_000_000, 50, 200);
			var weakFaded = UnitEffect.FactorPermille(10_000, 40_000, 120_000, 120_000, 100, 4_000_000, 50, 200);
			Assert.That(strong, Is.GreaterThan(faded));
			Assert.That(faded, Is.GreaterThan(1000).And.LessThan(1020));
			Assert.That(weakFaded, Is.LessThan(1000).And.GreaterThan(990));
		}

		[Test]
		public void TheFractionKeepsTheBuildEverythingFloor()
		{
			Assert.That(UnitEffect.Scale(40, 1000), Is.EqualTo(40));
			Assert.That(UnitEffect.Scale(40, 500), Is.EqualTo(20));
			Assert.That(UnitEffect.Scale(1, 500), Is.EqualTo(1), "a positive fraction never drops to 0");
			Assert.That(UnitEffect.Scale(0, 2000), Is.Zero, "a type the yaml does not want stays out");
		}

		sealed class Knobs : IBotLearnedKnobs
		{
			readonly string knob;
			readonly int? value;

			public Knobs(string knob, int? value)
			{
				this.knob = knob;
				this.value = value;
			}

			public string Asked { get; private set; }

			public bool TryResolvePermille(string k, out int permille)
			{
				Asked = k;
				permille = value ?? 1000;
				return value != null && k == knob;
			}
		}

		[Test]
		public void TheCentreIsTheLearnAllKnobOfTheTypeClampedOnce()
		{
			Assert.That(UnitEffectKnobs.Knob("tank"), Is.EqualTo("unit_effect.tank"));
			var k = new Knobs("unit_effect.tank", 1200);
			Assert.That(UnitEffectKnobs.Centre(k, "tank"), Is.EqualTo(1200));
			Assert.That(k.Asked, Is.EqualTo("unit_effect.tank"), "one knob per own unit type");
			Assert.That(UnitEffectKnobs.Centre(k, "rifle"), Is.EqualTo(1000), "a knob the snapshot does not hold = the prior");
			Assert.That(UnitEffectKnobs.Centre(null, "tank"), Is.EqualTo(1000), "no knob reader (LearnAll not on the player) = the prior");
			Assert.That(UnitEffectKnobs.Centre(new Knobs("unit_effect.tank", 5000), "tank"), Is.EqualTo(2000), "clamped to 500..2000");
			Assert.That(UnitEffectKnobs.Centre(new Knobs("unit_effect.tank", 60), "tank"), Is.EqualTo(500));
		}

		[Test]
		public void TheKnobFollowsTheFourValueRuleAndTheLa02TeamRule()
		{
			var table = LearnAllSnapshot.ParseText(@"BotLearnAll:
	Version: 1
	Knob@any__unit_effect.tank:
		Global: 1200
		Own@allies: 1100
		Enemy@soviet: 1400
");
			Assert.That(LearnAllBotModule.TryResolve(table, "tech", "unit_effect.tank", "allies", new[] { "soviet", "nod" }, "soviet", out var v), Is.True);
			var enemyEff = LearnAllMath.TeamEnemy(new[] { 1400, 1200 }, 1400);
			Assert.That(v, Is.EqualTo(LearnAllMath.Resolve(1200, 1100, enemyEff, 0)),
				"E_eff = geomean(all enemy players, main target); an unknown enemy faction reads G; S_obs unseen = the exact three-axis result");
			Assert.That(LearnAllBotModule.TryResolve(table, "tech", "unit_effect.rifle", "allies", null, null, out _), Is.False, "an unlearned type keeps the prior");
		}

		[Test]
		public void TheRowIsRegisteredAndOffByDefault()
		{
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("ub_unit_effect"));
			var u = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			Assert.That(u, Does.Contain("public readonly bool UnitEffectEnabled = false;"));
			Assert.That(u, Does.Contain("public readonly bool UnitEffectScoreHealers = false;"));
			Assert.That(RepoFile("mods/cameo/ai/ai.yaml"), Does.Not.Contain("UnitEffectEnabled"), "not armed in any bot block");
			Assert.That(RepoFile("mods/cameo/ai/ai.yaml"), Does.Contain("\tUnitEffectKnobCentre:\n\t\tRequiresCondition: genericbot && learn_all\n"), "the centre reads the LearnAll knobs, behind the learn_all switch");
		}

		[Test]
		public void RepeatTransfersRespectContactRoleEvidenceAndCounters()
		{
			var win = UnitEffect.RepeatTerm(200, 100, 200, 100, 4000, 2000, 1000, 2, false);
			UnitEffect.Repeat Donor(long x, long grade = 1, bool protect = false) =>
				UnitEffect.RepeatTerm(0, 100, 0, x, 4000, 500, 1000, grade, protect);

			Assert.That(UnitEffect.RepeatTerm(0, 0, 0, 4000, 4000, 500, 1000, 1, false).Delta, Is.Zero);
			Assert.That(Donor(3999).Delta, Is.Zero);
			Assert.That(Donor(4000, protect: true).Delta, Is.Zero);
			Assert.That(UnitEffect.RepeatTerm(200, 100, 200, 4000, 4000, 2000, 1000, 2, false).Delta, Is.Zero);

			// Third candidate is a first copy with no term. The total and its weight stay fixed.
			double[] Move(UnitEffect.Repeat other, double floor) =>
				UnitEffect.Redistribute([100, 100, 800], [win, other, default], floor);

			Assert.That(Move(Donor(4000), 1), Is.EqualTo(new double[] { 150, 50, 800 }));
			Assert.That(Move(Donor(4000), 80), Is.EqualTo(new double[] { 120, 80, 800 }));
			Assert.That(Move(Donor(4000, 3), 1), Is.EqualTo(new double[] { 100, 100, 800 }));
			Assert.That(Move(default, 1), Is.EqualTo(new double[] { 100, 100, 800 }));
		}

		[Test]
		public void TheOffPathLeavesTheRollFractionUntouched()
		{
			var u = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			Assert.That(u, Does.Contain("fractions[i] = RollParameters.Fraction(name);\n\t\t\t\tif (handed != null && handed.TryGetValue(name, out var handOverShare))\n\t\t\t\t\tfractions[i] = Math.Max(fractions[i], handOverShare);"));
			Assert.That(u, Does.Not.Contain("UnitEffectFraction("));
			Assert.That(u, Does.Contain("if (unitEffectOn && roles != null && pool.Count > 1 && unitEffect.Count > 0)\n\t\t\t\tcoreLift = FocusRepeats("));
			var focus = u.IndexOf("coreLift = FocusRepeats(", StringComparison.Ordinal);
			Assert.That(focus, Is.GreaterThan(u.IndexOf("ApplyKeepTypes(queue,", StringComparison.Ordinal)));
			Assert.That(focus, Is.LessThan(u.IndexOf("var decision = UnitPickArbiter.Decide(", StringComparison.Ordinal)));
			Assert.That(u, Does.Contain("var unitEffectOn = UnitEffectOn;"), "read once per roll");

			var p = RepoFile(Bots + "UnitBuilderBotModuleCA.UnitEffect.cs");
			Assert.That(p, Does.Contain("bool UnitEffectOn => UnitRollOn && Info.UnitEffectEnabled && !ablateUnitEffect.Off(player, AblationIds.UbUnitEffect);"));
			Assert.That(p, Does.Contain("void INotifyAppliedDamage.AppliedDamage(Actor self, Actor damaged, AttackInfo e)\n\t\t{\n\t\t\tif (!Info.UnitEffectEnabled ||"),
				"the damage notification returns first while the switch is off");
			Assert.That(p, Does.Contain("void INotifyDamage.Damaged(Actor self, AttackInfo e)\n\t\t{\n\t\t\tif (!Info.UnitEffectEnabled ||"));
			Assert.That(p, Does.Contain("if (!rollOrdered.Contains(name) || !unitEffect.ContainsKey(name) || !UnitEffectScored(name)"));
			Assert.That(p, Does.Contain("!damaged.CanBeViewedByPlayer(player)\n\t\t\t\t|| damaged.Owner == null"));
			var visible = p.IndexOf("!damaged.CanBeViewedByPlayer(player)", StringComparison.Ordinal);
			Assert.That(visible, Is.LessThan(p.IndexOf("var health = damaged.TraitOrDefault<IHealth>();", StringComparison.Ordinal)));
			Assert.That(visible, Is.LessThan(p.IndexOf("UnitEffectExpose(self);", StringComparison.Ordinal)));
			Assert.That(p, Does.Contain("var value = UnitEffect.DamageValueMilli(removed, victimCost, health.MaxHP);"));
			Assert.That(p, Does.Contain("e.TotalX += cost;\n\t\t\te.TotalN++;"), "every exposure (one instance, one window) counts once in N");
			Assert.That(p, Does.Contain("{kv.Key}:{kv.Value.TotalD}:{kv.Value.TotalX}:{kv.Value.TotalN}"), "the DEV totals row carries N for the N >= 3 evidence floor");
			Assert.That(p, Does.Contain("own={player.Faction?.InternalName ?? \"\"};personality={personality};"), "the DEV row keys own and personality as LearnAllBotModule reads them");
			Assert.That(p, Does.Contain("TraitsImplementing<IBotCurrentPersonality>().FirstEnabledTraitOrDefault()?.CurrentPersonality"));
			Assert.That(p, Does.Not.Contain("personality={rollPersonality}"));
			Assert.That(p, Does.Contain("int unitEffectLogTick = -UnitEffectLogInterval;"), "no int.MinValue start: now - int.MinValue wraps negative and the DEV row would never be written");
			Assert.That(p, Does.Not.Contain("SharedRandom").And.Not.Contain("LocalRandom").And.Not.Contain("RollDraw"), "no RNG call: the RNG stream of the roll is unchanged");
		}
	}
}
