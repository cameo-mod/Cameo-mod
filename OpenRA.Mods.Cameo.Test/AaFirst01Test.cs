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

namespace OpenRA.Mods.Cameo.Test
{
	// AA-FIRST-01 (USER game 2; row aa_first_01). The choice is tested directly; the world wiring and the arm by pins.
	[TestFixture]
	public sealed class AaFirst01Test
	{
		const string Dir = "mods/CA/Traits/BotModules/BotModuleLogic/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static readonly AaFirstCA.Defence[] Mixed =
		[
			new("sam", true, true), new("bunker", true, false), new("flak", true, true), new("turret", false, false),
		];

		[Test]
		public void DedicatedAntiAirComesFirstInOrdinalOrderUntilTheNeedIsMet()
		{
			Assert.That(AaFirstCA.First(Mixed, 0, 0, 2), Is.EqualTo(new[] { "flak", "sam" }));
			Assert.That(AaFirstCA.First(Mixed, 1, 5, 2), Is.EqualTo(new[] { "flak", "sam" }), "dual-role defences do not satisfy a dedicated need");
			Assert.That(AaFirstCA.First(Mixed, 2, 2, 2), Is.Empty);
		}

		[Test]
		public void WithNoDedicatedTypeTheDefencesThatHitAirServe()
		{
			AaFirstCA.Defence[] dual = [new("bunker", true, false), new("turret", false, false)];
			Assert.That(AaFirstCA.First(dual, 0, 1, 2), Is.EqualTo(new[] { "bunker" }));
			Assert.That(AaFirstCA.First(dual, 0, 2, 2), Is.Empty);
			Assert.That(AaFirstCA.First([], 0, 0, 2), Is.Empty);
		}

		[Test]
		public void TheNeedIsALearnedKnobWithBounds()
		{
			Assert.That(AaFirstCA.NeedKnob, Is.EqualTo("bb.aa_first_need"));
			Assert.That(AaFirstCA.PriorNeed, Is.InRange(AaFirstCA.MinNeed, AaFirstCA.MaxNeed));
			Assert.That(Source(Dir + "BaseBuilderQueueManagerCA.AaFirst01.cs"),
				Does.Contain("RefineryLearn.Resolve(aaFirstKnobs, AaFirstCA.NeedKnob, AaFirstCA.PriorNeed, AaFirstCA.MinNeed, AaFirstCA.MaxNeed)"));
		}

		[Test]
		public void S9OffersTheAntiAirFirstAndOnlyAfterASighting()
		{
			var defence = Source(Dir + "BaseBuilderQueueManagerCA.Pipeline01Defence.cs");
			var first = defence.IndexOf("var antiAir = AaFirstNames(names);", StringComparison.Ordinal);
			var objective = defence.IndexOf("yield return objective;", StringComparison.Ordinal);
			Assert.That(first, Is.GreaterThan(0));
			Assert.That(objective, Is.GreaterThan(first), "ahead of the front objective and the shuffled extras");
			Assert.That(defence, Does.Contain("&& Array.IndexOf(antiAir, kv.Key) < 0"), "no type is offered twice");

			var glue = Source(Dir + "BaseBuilderQueueManagerCA.AaFirst01.cs");
			Assert.That(glue, Does.Contain("if (intel == null || !intel.TryGetEnemyAirIntel(out var observed) || !observed)\n\t\t\t\treturn [];"));
		}

		[Test]
		public void TheFailedFeasibilityTestIsNamedOnTheSkipRow()
		{
			var pipeline = Source(Dir + "BaseBuilderQueueManagerCA.Pipeline01.cs");
			foreach (var test in new[] { "a1_a4_basic", "a5_relief_basic", "a5_power", "a6_first_refinery", "a6_ledger", "a6_stage", "a7_demand" })
				Assert.That(pipeline, Does.Contain($"NoteFailedTest(c.Name, \"{test}\");"), test);

			Assert.That(pipeline, Does.Contain("offered ? FailedTestDetail(kv.Key, rejection.Reason) : walkReason"));
		}

		[Test]
		public void TheRowIsOffInCodeAndArmedInTheYaml()
		{
			Assert.That(AblationIds.AaFirst01, Is.EqualTo("aa_first_01"));
			Assert.That(new BaseBuilderBotModuleCAInfo().AaFirst, Is.False, "off in code");
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tAaFirst: true\n"), "armed in the @generic block");
		}
	}
}
