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
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// YARD-LOST-ONE-HARVESTER-01 (under row yard_first_01): between the loss of the last yard and the start of the new MCV at most one harvester starts.
	[TestFixture]
	public sealed class YardLostOneHarvester01Test
	{
		const string Dir = "mods/CA/Traits/BotModules/";
		const int Latency = 30;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// The free factories of one visit are offered to harvesters one after the other, as the target step does; the value norm asks for more than there are factories.
		static int Starts(bool mcvOpen, int live, int queued, int refineries, int factories)
		{
			var started = 0;
			for (var i = 0; i < factories; i++)
				if (!YardRecoveryCA.HarvesterWaits(mcvOpen, live, queued + started, refineries))
					started++;

			return started;
		}

		[Test]
		public void AtMostOneHarvesterAndOnlyTheOnlyOneForAStandingRefinery()
		{
			Assert.That(Starts(true, 0, 0, 1, 4), Is.EqualTo(1), "one, the other three factories stay free");
			Assert.That(Starts(true, 0, 0, 3, 4), Is.EqualTo(1), "more refineries do not allow more");
			Assert.That(Starts(true, 0, 1, 1, 4), Is.Zero, "one is already in production");
			Assert.That(Starts(true, 1, 0, 1, 4), Is.Zero, "one lives");
			Assert.That(Starts(true, 0, 0, 0, 4), Is.Zero, "no refinery to serve");
			Assert.That(Starts(false, 0, 0, 1, 4), Is.EqualTo(4), "no open MCV need: the value norm alone decides");
			Assert.That(Starts(false, 5, 2, 1, 4), Is.EqualTo(4));
		}

		[Test]
		public void TheWaitHasFourExits()
		{
			Assert.That(YardRecoveryCA.McvOpen(false, 0, false, Latency, Latency, true, 0), Is.True);
			Assert.That(YardRecoveryCA.McvOpen(true, 0, false, Latency, Latency, true, 0), Is.False, "a yard stands");
			Assert.That(YardRecoveryCA.McvOpen(false, 0, true, Latency, Latency, true, 0), Is.False, "the MCV is in a queue");
			Assert.That(YardRecoveryCA.McvOpen(false, 0, false, 0, Latency, true, 0), Is.False, "the MCV was ordered and is not in the queue yet");
			Assert.That(YardRecoveryCA.McvOpen(false, 0, false, Latency - 1, Latency, true, 0), Is.False);
			Assert.That(YardRecoveryCA.McvOpen(false, 1, false, Latency, Latency, true, 0), Is.False, "an MCV lives");
			Assert.That(YardRecoveryCA.McvOpen(false, 0, false, Latency, Latency, false, 0), Is.False, "no factory can build one");
			Assert.That(YardRecoveryCA.McvOpen(false, 0, false, Latency, Latency, true, 2 * YardRecoveryCA.MaxHoldTicks), Is.False, "the deadline of the loss");
		}

		// A running head without a top-up slot, or an empty slot and no cash: the factory offers the MCV on every visit and no start ever comes.
		[TestCase("blocked head")]
		[TestCase("open slot, empty bank")]
		public void AnOfferThatNeverStartsEndsWithTheDeadlineOfTheLoss(string reason)
		{
			var deadline = 2 * YardRecoveryCA.MaxHoldTicks;
			var waited = 0;
			for (var dead = 0; dead < deadline + 500; dead += 25)
				if (YardRecoveryCA.HarvesterWaits(YardRecoveryCA.McvOpen(false, 0, false, 100000, Latency, true, dead), 1, 0, 1))
					waited = dead;

			Assert.That(waited, Is.EqualTo(deadline - 25), reason);
			Assert.That(YardRecoveryCA.HoldCash(2000, 0, 0, deadline - 1), Is.True, "the cash hold has the same end");
			Assert.That(YardRecoveryCA.HoldCash(2000, 0, 0, deadline), Is.False);
		}

		[Test]
		public void ANewLossStartsANewDeadlineAndAVisitDoesNot()
		{
			Assert.That(YardRecoveryCA.McvOpen(false, 0, false, Latency, Latency, true, 2 * YardRecoveryCA.MaxHoldTicks + 1), Is.False, "the old loss is over");
			Assert.That(YardRecoveryCA.McvOpen(false, 0, false, Latency, Latency, true, 0), Is.True, "a new one counts from zero");
			var clock = Source(Dir + "UnitBuilderBotModuleCA.YardRecovery01.cs");
			Assert.That(clock, Does.Contain("if (dead && !yardDead)\n\t\t\t\tyardDeadSince = world.WorldTick;"), "set when a loss begins");
			Assert.That(Regex.Matches(clock, @"yardDeadSince = ").Count, Is.EqualTo(1), "and nowhere else");
			Assert.That(Source(Dir + "UnitBuilderBotModuleCA.YardLostHarvester01.cs"), Does.Contain("yardDead ? world.WorldTick - yardDeadSince : 0)"));
		}

		[Test]
		public void TheOneHarvesterIsGrantedOnCountsOfThisTick()
		{
			Assert.That(YardRecoveryCA.HarvesterWaits(true, 0, 0, 1), Is.False, "the old sample grants it");
			Assert.That(YardRecoveryCA.HarvesterWaits(true, 1, 0, 1), Is.True, "one was taken over since");
			Assert.That(YardRecoveryCA.HarvesterWaits(true, 0, 1, 1), Is.True, "one was queued since");
			Assert.That(YardRecoveryCA.HarvesterWaits(true, 0, 0, 0), Is.True, "the refinery fell since");
			Assert.That(HarvesterTarget.EffectiveQueued(0, 1, 0, Latency), Is.EqualTo(1), "a start of this tick survives the count");
			var glue = Source(Dir + "UnitBuilderBotModuleCA.YardLostHarvester01.cs");
			var count = glue.IndexOf("if (harvesterCountTick != now)\n\t\t\t{\n\t\t\t\tharvesterCountTick = -1;\n\t\t\t\tRefreshHarvesterCounts();", StringComparison.Ordinal);
			Assert.That(count, Is.GreaterThan(glue.IndexOf("harvesterRefineries))\n\t\t\t\treturn true;", StringComparison.Ordinal)), "only when the old counts would grant it");
			Assert.That(count, Is.LessThan(glue.IndexOf("return YardRecoveryCA.HarvesterWaits(true,", StringComparison.Ordinal)));
		}

		[Test]
		public void EveryHarvesterStartAsksTheRule()
		{
			var target = Source(Dir + "UnitBuilderBotModuleCA.HarvesterTarget.cs");
			var guard = target.IndexOf("var yardLost = YardLostHarvesterWaits();", StringComparison.Ordinal);
			Assert.That(guard, Is.GreaterThan(0), "the guard of the parallel starts, the requests and the unit roll");
			Assert.That(guard, Is.LessThan(target.IndexOf("var over = HarvesterPlan.OverCap(", StringComparison.Ordinal)), "it may count again, so it comes before the cap");
			Assert.That(target, Does.Contain("over |= yardLost;"));
			var hold = target.IndexOf("if (harvestersLive > 0 && YardCashHold())", StringComparison.Ordinal);
			var rule = target.IndexOf("if (YardLostHarvesterWaits())", StringComparison.Ordinal);
			Assert.That(hold, Is.GreaterThan(0));
			Assert.That(rule, Is.GreaterThan(hold));
			Assert.That(rule, Is.LessThan(target.IndexOf("ProductionQueue best = null;", rule, StringComparison.Ordinal)), "the target step asks before it looks for a factory");
			Assert.That(target, Does.Not.Contain("#if CAMEO_DEV_LOGGING\n\t\tint harvesterRefineries;"), "the rule reads the refinery count in every build");
			Assert.That(target, Does.Not.Contain("#if CAMEO_DEV_LOGGING\n\t\t\tharvesterRefineries = refineries;"));

			Assert.That(Source(Dir + "UnitBuilderBotModuleCA.HarvRequestEvent01.cs"), Does.Contain("|| HarvesterOverCap(offer.Item.Name))"), "asked again before each start");
			Assert.That(Source(Dir + "UnitBuilderBotModuleCA.NwPaygo.cs"), Does.Contain("if (HarvesterTargetOn && HarvesterOverCap(intent.Name))"));
			Assert.That(Source(Dir + "UnitBuilderBotModuleCA.HarvEarlySlot01.cs"), Does.Contain("(HarvesterTargetOn && HarvesterOverCap(intent.Name))"));
		}

		[Test]
		public void TheRuleNeedsTheRebuildStepAndReadsTheWorldOncePerTick()
		{
			var glue = Source(Dir + "UnitBuilderBotModuleCA.YardLostHarvester01.cs");
			Assert.That(glue, Does.Contain("if (!YardFirstOn || !McvRebuildOn)\n\t\t\t\treturn false;"), "nothing waits for an MCV nobody starts");
			Assert.That(glue, Does.Contain("if (yardLostTick != now)"));
			Assert.That(glue, Does.Contain("!yardLostMcvOpen || now - mcvStartTick < McvOrderLatencyTicks"), "a start later in the same tick counts");
			Assert.That(Regex.Matches(glue, "ActorsHavingTrait<").Count, Is.EqualTo(1));
			Assert.That(glue, Does.Not.Contain("QueueOrder("), "it only answers, it orders nothing");
		}
	}
}
