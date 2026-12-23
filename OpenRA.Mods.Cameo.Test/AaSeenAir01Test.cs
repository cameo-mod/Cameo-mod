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
	// AA-SEEN-AIR-01 (SMART-B4 first half; row aa_seen_air_01). The count is tested directly; the world wiring, the arm and the frozen key by pins.
	[TestFixture]
	public sealed class AaSeenAir01Test
	{
		const string Dir = "mods/CA/Traits/BotModules/BotModuleLogic/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// base need, seen air value, gain percent, unit cost, need
		[TestCase(2, 0, 25, 800, 2, TestName = "no aircraft remembered: the AA-FIRST need")]
		[TestCase(2, 14400, 0, 800, 2, TestName = "a share of 0: the AA-FIRST need")]
		[TestCase(2, 14400, 25, 0, 2, TestName = "no cost known: the AA-FIRST need")]
		[TestCase(2, 14400, 25, 800, 5, TestName = "twelve aircraft of 1200: 3600 of anti-air value, five of 800 (rounded up)")]
		[TestCase(2, 1200, 25, 800, 2, TestName = "one aircraft: one would do, the AA-FIRST need is higher")]
		[TestCase(1, 1, 25, 800, 1, TestName = "any seen value asks for at least one")]
		[TestCase(2, 14400, 100, 800, 12, TestName = "value parity would be 18: the safety cap")]
		[TestCase(2, 14400, 400, 800, 12, TestName = "the highest share: the safety cap")]
		[TestCase(6, 3200, 25, 800, 6, TestName = "never below the AA-FIRST need")]
		[TestCase(2, 3200, 25, 800, 2, TestName = "exactly one unit of value wanted: the AA-FIRST need stands")]
		[TestCase(2, 6400, 50, 800, 4, TestName = "an exact division is not rounded up")]
		public void TheNeedFollowsTheSeenAirValue(int baseNeed, long seenAir, int gain, int cost, int need)
		{
			Assert.That(AaSeenAirCA.Need(baseNeed, seenAir, gain, cost), Is.EqualTo(need));
		}

// AA-FIRST number, wanted, allowed past the doctrine hold
		[TestCase(2, 5, 4, TestName = "twice the AA-FIRST number passes the hold, the fifth gun waits")]
		[TestCase(2, 12, 4, TestName = "also at the cap")]
		[TestCase(2, 3, 3, TestName = "below twice: all pass")]
		[TestCase(2, 2, 2, TestName = "the AA-FIRST number itself always passes")]
		[TestCase(6, 12, 12, TestName = "read from the setting: six gives twelve")]
		[TestCase(1, 12, 2, TestName = "read from the setting: one gives two")]
		public void OnlyTwiceTheAaFirstNumberPassesTheDoctrineHold(int baseNeed, int wanted, int allowed)
		{
			Assert.That(AaSeenAirCA.PastHold(baseNeed, wanted), Is.EqualTo(allowed));
		}

		[Test]
		public void TheStartValuesLieInTheirClamps()
		{
			Assert.That(AaSeenAirCA.GainKnob, Is.EqualTo("aa.seen_air_gain_pct"));
			Assert.That(new[] { AaSeenAirCA.PriorGain, AaSeenAirCA.MinGain, AaSeenAirCA.MaxGain }, Is.EqualTo(new[] { 25, 0, 400 }));
			Assert.That(AaSeenAirCA.MaxNeed, Is.EqualTo(12));
			Assert.That(AblationIds.AaSeenAir01, Is.EqualTo("aa_seen_air_01"));
		}

		[Test]
		public void TheWiringIsBehindTheSwitchAndReadsOnlyTheFogMemory()
		{
			var glue = Source(Dir + "BaseBuilderQueueManagerCA.AaSeenAir01.cs");
			Assert.That(glue, Does.Contain("if (!baseBuilder.AaSeenAirArmed || ablateAaSeenAir.Off(player, AblationIds.AaSeenAir01))\n\t\t\t\treturn need;"));
			Assert.That(glue, Does.Contain("if (aaSeenProvider == null || !aaSeenProvider.TryGetEnemyComposition(out var valueByActorType))\n\t\t\t\treturn 0;"), "no provider is no sighting");
			Assert.That(glue, Does.Contain("info.HasTraitInfo<AircraftInfo>()"), "what flies comes from the trait, not from a type list");
			Assert.That(glue, Does.Contain("if (aaSeenTick < 0 || world.WorldTick - aaSeenTick >= AaSeenAirCA.RefreshTicks)"), "the memory is summed on a budget");
			foreach (var banned in new[] { "world.Actors", "FindActorsInCircle", "ActorsHavingTrait", "Info.Name ==", "new Order(" })
				Assert.That(glue, Does.Not.Contain(banned), banned);

			var first = Source(Dir + "BaseBuilderQueueManagerCA.AaFirst01.cs");
			Assert.That(first, Does.Contain("return AaFirstCA.First(buildable, ownedDedicated, ownedHitsAir, AaSeenNeed(need, buildable, pastHold));"));
			Assert.That(glue, Does.Contain("return pastHold ? AaSeenAirCA.PastHold(need, seen) : seen;"));
			Assert.That(Source(Dir + "BaseBuilderQueueManagerCA.DoctrineAntiAir01.cs"), Does.Contain("=> antiAir = AaFirstNames(buildableNames, true);"), "the hold asks with the limit");
			Assert.That(Source(Dir + "BaseBuilderQueueManagerCA.Pipeline01Defence.cs"), Does.Contain("var antiAir = AaFirstNames(names);"), "the defence stage asks for all that is wanted");
			Assert.That(first.IndexOf("!intel.TryGetEnemyAirIntel(out var observed) || !observed", StringComparison.Ordinal),
				Is.LessThan(first.IndexOf("AaSeenNeed(need, buildable, pastHold)", StringComparison.Ordinal)), "only after a real air sighting");
		}

		[Test]
		public void TheSwitchIsOffInCodeArmedOnceAndTheKeyIsHeld()
		{
			var module = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(module, Does.Contain("public readonly bool AaSeenAir = false;"));
			Assert.That(module, Does.Contain("public bool AaSeenAirArmed => Info.AaSeenAir && AaFirstArmed;"), "it needs AA-FIRST-01");
			var ai = Source("packaging/ai.yaml");
			Assert.That(ai.Split("\t\tAaSeenAir: true\n").Length - 1, Is.EqualTo(1), "armed in the @generic block only");
			var registry = Source("packaging/learnables.yaml");
			var start = registry.IndexOf("\n    aa.seen_air_gain_pct:\n", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0));
			var end = registry.IndexOf("\n    ", registry.IndexOf("state:", start, StringComparison.Ordinal), StringComparison.Ordinal);
			var row = end < 0 ? registry[start..] : registry[start..end];
			Assert.That(row, Does.Contain("\n        rank: 509\n").And.Contain("\n        prior: 25\n").And.Contain("\n        state: frozen_until_training_gate"));
		}
	}
}
