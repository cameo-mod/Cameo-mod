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
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>ATTACK-BAR-LEARNED-01 (row wave_bar_learned): the learned start bar of a 1v1.</summary>
	[TestFixture]
	public sealed class WaveStartBarTest
	{
		const string Bots = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static string Between(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), from);
			var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), to);
			return text[start..end];
		}

		[TestCase(12, 6000, 750, 9, 4500)]
		[TestCase(12, 6000, 500, 6, 3000)]
		[TestCase(12, 6000, 1000, 12, 6000)]
		[TestCase(12, 6000, 1250, 15, 7500)]
		[TestCase(14, 7200, 750, 11, 5400)]
		[TestCase(7, 3600, 500, 5, 1800)]
		[TestCase(5, 2400, 500, 5, 1200)]
		[TestCase(2, 1200, 500, 2, 600)]
		[TestCase(0, 0, 750, 0, 0)]
		[TestCase(-1, -1, 750, -1, -1)]
		public void BothBarsScaleTogetherAndNoTierGoesBelowFiveUnitsOrItsOwnLowerBar(int tierUnits, int tierValue, int permille, int units, int value)
		{
			Assert.That(WaveStartBar.Units(tierUnits, permille), Is.EqualTo(units));
			Assert.That(WaveStartBar.Value(tierValue, permille), Is.EqualTo(value));
		}

		[Test]
		public void TheFactorStaysInsideItsBounds()
		{
			Assert.That(WaveStartBar.Units(12, 1), Is.EqualTo(WaveStartBar.Units(12, WaveStartBar.Min)));
			Assert.That(WaveStartBar.Value(6000, 9000), Is.EqualTo(WaveStartBar.Value(6000, WaveStartBar.Max)));
			for (var tier = 5; tier <= 24; tier++)
				for (var permille = WaveStartBar.Min; permille <= WaveStartBar.Max; permille += 50)
					Assert.That(WaveStartBar.Units(tier, permille), Is.GreaterThanOrEqualTo(WaveStartBar.MinUnits), $"tier {tier} permille {permille}");
		}

		[Test]
		public void AHeavyRosterStillNeedsFiveUnits()
		{
			// The value-aware bar drops with an expensive roster; in a 1v1 its floor is the fixed five units.
			var units = WaveStartBar.Units(12, WaveStartBar.Prior);
			var value = WaveStartBar.Value(6000, WaveStartBar.Prior);
			Assert.That(WaveBarValueAware.UnitBar(units, value, 4, 4 * 3000, WaveStartBar.MinUnits), Is.EqualTo(5));
			Assert.That(WaveBarValueAware.UnitBar(units, value, 20, 20 * 300, WaveStartBar.MinUnits), Is.EqualTo(9));
		}

		[TestCase(1, 0, true)]
		[TestCase(1, 1, false)]
		[TestCase(2, 0, false)]
		[TestCase(2, 1, false)]
		[TestCase(0, 0, false)]
		public void OnlyOneAgainstOneIsADuel(int enemies, int allies, bool expected) =>
			Assert.That(WaveStartBar.IsDuel(enemies, allies), Is.EqualTo(expected));

		[TestCase(4500, 4500, true)]
		[TestCase(6750, 4500, true)]
		[TestCase(6751, 4500, false)]
		[TestCase(0, 4500, false)]
		[TestCase(4500, 0, false)]
		public void OnlyAWaveCloseToTheBarSaysSomethingAboutIt(long wave, int bar, bool expected) =>
			Assert.That(WaveStartBar.NearBar(wave, bar), Is.EqualTo(expected));

		[Test]
		public void TheFactorActsInTheOneSourceOfTheBarsAndOnlyThere()
		{
			var waveMin = Source(Bots + "SquadManagerBotModuleCA.WaveMin.cs");
			Assert.That(waveMin, Does.Contain("(int Units, int Value) WaveMinTierBars() => WaveMinScaledBars(WaveStartPermille());"));

			var all = string.Empty;
			foreach (var f in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "source", Bots), "SquadManagerBotModuleCA*.cs"))
				all += File.ReadAllText(f).Replace("\r\n", "\n");

			Assert.That(Regex.Matches(all, @"WaveStartBar\.Units\(").Count, Is.EqualTo(1));
			Assert.That(Regex.Matches(all, @"WaveStartBar\.Value\(").Count, Is.EqualTo(1));
			Assert.That(Regex.Matches(all, @"WavePincerBars\(\)").Count, Is.EqualTo(5), "the definition and the four pincer sites");
			Assert.That(Regex.Matches(all, @"WaveStartRefresh\(\);").Count, Is.EqualTo(2), "the first read and the publish pass");
		}

		[Test]
		public void TheFactorIsReadAgainOnlyWhileNoOrderIsOpen()
		{
			var publish = Between(Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs"), "void TeamLeadPublish(TeamLeadTeam team, int now)", "void TeamLeadPromoteRally(");
			var open = publish.IndexOf("if (now < initialAttackDelay || TeamLeadOpenOrder() != null)", StringComparison.Ordinal);
			var refresh = publish.IndexOf("WaveStartRefresh();", StringComparison.Ordinal);
			var bars = publish.IndexOf("WaveMinActive ? WaveMinBars() : (0, 0)", StringComparison.Ordinal);
			Assert.That(open, Is.GreaterThanOrEqualTo(0));
			Assert.That(refresh, Is.GreaterThan(open), "an open order returns first");
			Assert.That(bars, Is.GreaterThan(refresh), "this pass uses the value it read");
		}

		[Test]
		public void OneWaveResultMovesOneValue()
		{
			var floor = Between(Source(Bots + "SquadManagerBotModuleCA.WaveBar.cs"), "int WaveBarFloor()", "int WaveBarOrderSeq()");
			Assert.That(floor.IndexOf("return WaveStartBar.MinUnits;", StringComparison.Ordinal), Is.LessThan(floor.IndexOf("TeamLeadRaiderKnob(", StringComparison.Ordinal)),
				"in a 1v1 the unit floor is fixed before its knob is read");

			var credit = Source(Bots + "SquadManagerBotModuleCA.WaveCredit.cs");
			var gate = Between(credit, "void WaveGate(", "void WaveStartGate(");
			Assert.That(gate.IndexOf("WaveStartGate(order, seats, arrived);\n\t\t\t\treturn;", StringComparison.Ordinal),
				Is.InRange(0, gate.IndexOf("waveProof.Register(WaveBarValueAware.FloorKnob, 3);", StringComparison.Ordinal)), "a 1v1 never registers the floor");
			Assert.That(credit, Does.Contain("waveChannel ??= waveProof.Register(WaveStartBar.Knob, 3);"));
		}

		[Test]
		public void EveryLaunchedWaveWritesOneRow()
		{
			var sync = Source(Bots + "SquadManagerBotModuleCA.TeamPushSync.cs");
			Assert.That(sync, Does.Contain("void TeamPushSyncSchedule(TeamLeadOrder order, int now)\n\t\t{\n\t\t\tAttackBarRow(order, now);\n"), "every push decision comes through here");
			var row = Between(Source(Bots + "SquadManagerBotModuleCA.WaveStartBar.cs"), "void AttackBarRow(", "#if CAMEO_DEV_LOGGING");
			Assert.That(row, Does.Contain("if (!DecisionLogOn)\n\t\t\t\treturn;"));
			foreach (var field in new[] { "wave_units", "wave_value", "bar_units", "bar_value", "tier_units", "tier_value", "permille", "start_permille" })
				Assert.That(row, Does.Contain("\"" + field + "\""));
		}

		[Test]
		public void TheSwitchIsOffInCodeArmedInTheSixGenericBlocksAndTheValueHasItsRow()
		{
			Assert.That(AblationIds.WaveBarLearned, Is.EqualTo("wave_bar_learned"));
			Assert.That(Source(Bots + "SquadManagerBotModuleCAInfo.ArmyBlob.cs"), Does.Contain("public readonly bool WaveBarLearned = false;"));
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), @"\n\t\tWaveBarLearned: true\n").Count, Is.EqualTo(6), "the six generic blocks, not classic");

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  wave_bar_learned: capability "));
			Assert.That(switches, Does.Contain("\n    SquadManagerBotModuleCA:\n      WaveBarLearned: true\n"));

			var registry = Source("packaging/learnables.yaml") + "\n    end.of_file:\n";
			var row = Between(registry, "\n    " + WaveStartBar.Knob + ":\n        rank: 494\n", "\n    end.of_file:\n");
			Assert.That(row, Does.Contain($"\n        bounds: min={WaveStartBar.Min},max={WaveStartBar.Max},safety_floor={WaveStartBar.Min},unit=permille\n"));
			Assert.That(row, Does.Contain($"\n        prior: {WaveStartBar.Prior}\n"));
			Assert.That(row, Does.Contain("\n        switch: wave_bar_learned\n"));
		}

#if CAMEO_DEV_LOGGING
		[TestCase(13, 0, 1)]
		[TestCase(48, 0, 1)]
		[TestCase(49, 0, 0)]
		[TestCase(20, 16, -1)]
		[TestCase(20, 15, 0)]
		public void AWaveOfUpTo48UnitsIsJudgedByTheSameRule(int count, int alive, int sign) =>
			Assert.That(SquadManagerBotModuleCA.WaveSurvivalSign(true, count, alive, 1000, 0, 48), Is.EqualTo(sign));
#endif
	}
}
