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
	/// UNIT-EFFECT-01 (row ub_unit_effect, default off; design p0/unit_effect/UNIT_EFFECT_01_DESIGN.md 4b66333a). The roll fraction of a scored own unit type is scaled by its learned centre
	/// x its in-match effectiveness factor (damage value of its own hits per exposed own cost, decayed by q per 25 ticks). Unscored types (no damaging own armament, a heal/repair armament,
	/// a cargo-fire carrier) keep their fraction exactly. The centre follows the designer 4-value rule.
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

		[Test]
		public void TheCentreFollowsTheFourValueRule()
		{
			Assert.That(UnitEffect.CentrePermille(1000, null, null, null), Is.EqualTo(1000));
			Assert.That(UnitEffect.CentrePermille(1200, null, null, null), Is.EqualTo(1200), "new own/enemy values start at the global value");

			var three = UnitEffect.GeoMeanPermille(new[] { 1200, 800, 1500 });
			Assert.That(UnitEffect.CentrePermille(1200, 800, 1500, null), Is.EqualTo(UnitEffect.GeoMeanPermille(new[] { 1200, 800, 1500, three })),
				"a new style value starts at the 3-value result");
			Assert.That(Math.Abs(UnitEffect.CentrePermille(1200, 800, 1500, null) - three), Is.LessThanOrEqualTo(1), "... so it changes nothing until learned");
			Assert.That(UnitEffect.CentrePermille(1000, 1000, 1000, 1600), Is.EqualTo(UnitEffect.GeoMeanPermille(new[] { 1000, 1000, 1000, 1600 })));

			// team games: geomean(the aggregate over every enemy player, the main target)
			Assert.That(UnitEffect.EnemyEffPermille(new[] { 800, 800, 1250 }, null), Is.EqualTo(UnitEffect.GeoMeanPermille(new[] { 800, 800, 1250 })));
			Assert.That(UnitEffect.EnemyEffPermille(new[] { 800, 1250 }, 1250), Is.EqualTo(UnitEffect.GeoMeanPermille(new[] { UnitEffect.GeoMeanPermille(new[] { 800, 1250 }), 1250 })));
			Assert.That(UnitEffect.EnemyEffPermille(Array.Empty<int>(), null), Is.Null);
		}

		const string Centres = "UnitEffectCentres:\n\tTable@tech:\n\t\tGlobal:\n\t\t\ttank: 1200\n\t\tOwn@allies:\n\t\t\ttank: 1100\n\t\tEnemy@soviet:\n\t\t\ttank: 1400\n"
			+ "\tTable@any:\n\t\tGlobal:\n\t\t\ttank: 900\n\t\t\tbig: 5000\n";

		[Test]
		public void TheLearnedFileParsesPerPersonalityWithMissingScopesAtTheGlobalValue()
		{
			var table = UnitEffectCentreTable.Parse(MiniYaml.FromString(Centres, "centres"));
			Assert.That(table.TableCount, Is.EqualTo(2));
			var enemyEff = UnitEffect.EnemyEffPermille(new[] { 1400, 1200 }, 1400);
			Assert.That(table.Centre("tech", "allies", new[] { "soviet", "" }, "soviet", null, "tank"), Is.EqualTo(UnitEffect.CentrePermille(1200, 1100, enemyEff, null)),
				"an unknown enemy faction reads the global value");
			Assert.That(table.Centre("rusher", "allies", new[] { "soviet" }, null, null, "tank"), Is.EqualTo(900), "a personality with no table reads Table@any");
			Assert.That(table.Centre("rusher", "allies", null, null, null, "big"), Is.EqualTo(2000), "values are clamped to 500..2000 on read");
			Assert.That(table.Centre("tech", "allies", null, null, null, "unknown"), Is.EqualTo(1000));
			Assert.That(UnitEffectCentreTable.Parse(MiniYaml.FromString("Other:\n", "x")).Centre("tech", "", null, null, null, "tank"), Is.EqualTo(1000), "no file content = neutral");
		}

		[Test]
		public void TheRowIsRegisteredAndOffByDefault()
		{
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("ub_unit_effect"));
			var u = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			Assert.That(u, Does.Contain("public readonly bool UnitEffectEnabled = false;"));
			Assert.That(u, Does.Contain("public readonly bool UnitEffectScoreHealers = false;"));
			Assert.That(RepoFile("mods/cameo/ai/ai.yaml"), Does.Not.Contain("UnitEffectEnabled"), "not armed in any bot block");
		}

		[Test]
		public void TheOffPathLeavesTheRollFractionUntouched()
		{
			var u = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			Assert.That(u, Does.Contain("fractions[i] = RollParameters.Fraction(name);\n\t\t\t\tif (unitEffectOn)\n\t\t\t\t\tfractions[i] = UnitEffectFraction(name, fractions[i]);"),
				"the effect term is one guarded line after the yaml fraction");
			Assert.That(u, Does.Contain("var unitEffectOn = UnitEffectOn;"), "read once per roll");

			var p = RepoFile(Bots + "UnitBuilderBotModuleCA.UnitEffect.cs");
			Assert.That(p, Does.Contain("bool UnitEffectOn => UnitRollOn && Info.UnitEffectEnabled && !ablateUnitEffect.Off(player, AblationIds.UbUnitEffect);"));
			Assert.That(p, Does.Contain("void INotifyAppliedDamage.AppliedDamage(Actor self, Actor damaged, AttackInfo e)\n\t\t{\n\t\t\tif (!Info.UnitEffectEnabled ||"),
				"the damage notification returns first while the switch is off");
			Assert.That(p, Does.Contain("void INotifyDamage.Damaged(Actor self, AttackInfo e)\n\t\t{\n\t\t\tif (!Info.UnitEffectEnabled ||"));
			Assert.That(p, Does.Contain("if (fraction <= 0 || !UnitEffectScored(type))\n\t\t\t\treturn fraction;"), "an unscored type keeps its fraction byte for byte");
			Assert.That(p, Does.Contain("m = Math.Max(UnitEffect.Neutral, m);"), "a type with no completed copy or no exposure is never lowered");
			Assert.That(p, Does.Not.Contain("SharedRandom").And.Not.Contain("LocalRandom").And.Not.Contain("RollDraw"), "no RNG call: the RNG stream of the roll is unchanged");
		}
	}
}
