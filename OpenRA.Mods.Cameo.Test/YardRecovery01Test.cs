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
	// YARD-RECOVERY-01 (rows mcv_topup_slot_01, yard_first_01, yard_cancel_head_01). The rules are tested directly; the wiring, the arms and the rows by pins.
	[TestFixture]
	public sealed class YardRecovery01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");
		static string Glue => Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.YardRecovery01.cs");
		static string Builder => Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");

		[Test]
		public void TheMcvGoesFirstUnlessTheLastHarvesterIsGoneAndItIsNotAffordable()
		{
			Assert.That(YardRecoveryCA.McvFirst(3, 0, 2500), Is.True);
			Assert.That(YardRecoveryCA.McvFirst(0, 2500, 2500), Is.True);
			Assert.That(YardRecoveryCA.McvFirst(0, 2499, 2500), Is.False, "income first");
		}

		[Test]
		public void TheCashHoldEndsWithTheMoneyAndWithTime()
		{
			Assert.That(YardRecoveryCA.HoldCash(2000, 1999, 0, 0), Is.True);
			Assert.That(YardRecoveryCA.HoldCash(2000, 2000, 0, 0), Is.False, "the bank covers it");
			Assert.That(YardRecoveryCA.HoldCash(0, 0, 0, 0), Is.False, "nothing to pay");
			Assert.That(YardRecoveryCA.HoldCash(2000, 0, YardRecoveryCA.MaxHoldTicks - 1, 2 * YardRecoveryCA.MaxHoldTicks - 1), Is.True);
			Assert.That(YardRecoveryCA.HoldCash(2000, 0, YardRecoveryCA.MaxHoldTicks, YardRecoveryCA.MaxHoldTicks), Is.False, "bounded");
			Assert.That(YardRecoveryCA.HoldCash(2000, 0, 0, 2 * YardRecoveryCA.MaxHoldTicks), Is.False, "restarts cannot stretch it");
		}

		[Test]
		public void ACancelNeedsALongItemAndAnAffordableMcv()
		{
			Assert.That(YardRecoveryCA.CancelHead(251, 250, 2000, 500, 2500), Is.True, "the refund counts");
			Assert.That(YardRecoveryCA.CancelHead(250, 250, 9000, 0, 2500), Is.False, "it ends soon");
			Assert.That(YardRecoveryCA.CancelHead(251, 250, 1999, 500, 2500), Is.False, "not affordable");
		}

		[Test]
		public void TheRollTakesTheSlotAnEmptyQueueRuleNeverSees()
		{
			// A serial queue with one item and 20 ticks left: the unit roll gets a slot, "nothing queued" never becomes true at a visit.
			Assert.That(QueueDepthCA.FreeSlots(1, 20, 30), Is.GreaterThan(0));
			Assert.That(QueueDepthCA.FreeSlots(1, 30, 30), Is.EqualTo(0));
			Assert.That(Builder, Does.Contain("if (PaygoFreeSlots(queue) <= 0 && !McvTopUpFree(queue))"));
			Assert.That(Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.NwPaygo.cs"),
				Does.Contain("(PaygoFreeSlots(queue) <= 0 && !(mcv && McvTopUpFree(queue)) && !(earlyHarvester && HarvTopUpFree(queue)))"), "an MCV request; a harvester only from its own early step");
			Assert.That(Glue, Does.Contain("QueueDepthCA.FreeSlots(queue.AllQueued().Count(), LoadedBuildTicks(queue), visitGapTicks) > 0;"), "the roll's own rule");
		}

		[Test]
		public void TheRebuildRunsBeforeTheHarvestersOnlyUnderTheRow()
		{
			var u = Builder;
			var first = u.IndexOf("if (YardFirstOn && McvRebuildOn && yardDead && YardMcvFirst())\n\t\t\t\tTryRebuildMcv(bot);", StringComparison.Ordinal);
			Assert.That(first, Is.GreaterThan(0), "only once the yard is known dead: McvFirst is never skipped");
			Assert.That(first, Is.LessThan(u.IndexOf("if (harvesterFirst && HarvesterTargetOn)", StringComparison.Ordinal)));
			Assert.That(u, Does.Contain("if (mcvVisitTick == now)\n\t\t\t\treturn;"), "one rebuild pass per tick");
			Assert.That(u, Does.Contain("if (YardCashHold())\n\t\t\t{\n\t\t\t\tNoteProductionGate(\"held_yard_mcv\");"));
			Assert.That(Regex.Matches(Glue, "if \\(!yardDead \\|\\| !YardFirstOn\\)\n\t\t\t\treturn false;").Count, Is.EqualTo(1), "row off = no hold");
		}

		[Test]
		public void TheMcvIsOrderedBeforeTheCancelAndBehindTheHead()
		{
			var g = Glue;
			var start = g.IndexOf("bot.QueueOrder(Order.StartProduction(best.Actor, bestMcv.Name, 1, false));", StringComparison.Ordinal);
			var cancel = g.IndexOf("bot.QueueOrder(Order.CancelProduction(best.Actor, bestHead.Item, ", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0));
			Assert.That(cancel, Is.GreaterThan(start));
			Assert.That(Builder, Does.Contain("if (YardCancelOn && TryYardCancelHead(bot, queues))\n\t\t\t\t\treturn;"));
		}

		[Test]
		public void TheRowsAreOffInCodeAndArmedForTheGenericBot()
		{
			var info = new UnitBuilderBotModuleCAInfo();
			Assert.That(info.McvTopUpSlot || info.YardFirst || info.YardCancelHead, Is.False);
			Assert.That(info.YardCancelWaitTicks, Is.EqualTo(250));

			var ai = Source("packaging/ai.yaml");
			foreach (var key in new[] { "McvTopUpSlot", "YardFirst", "YardCancelHead" })
				Assert.That(Regex.Matches(ai, "\n\t\t" + key + ": true\n").Count, Is.EqualTo(1), key);

			var knob = Source("packaging/learnables.yaml");
			Assert.That(knob, Does.Contain("    " + YardRecoveryCA.CancelWaitKnob + ":\n        rank: 516\n"));
			Assert.That(knob, Does.Contain("bounds: min=" + YardRecoveryCA.MinCancelWait + ",max=" + YardRecoveryCA.MaxCancelWait + ",safety_floor=0,unit=ticks"));
			Assert.That(AblationIds.McvTopUpSlot01, Is.EqualTo("mcv_topup_slot_01"));
			Assert.That(AblationIds.YardFirst01, Is.EqualTo("yard_first_01"));
			Assert.That(AblationIds.YardCancelHead01, Is.EqualTo("yard_cancel_head_01"));
		}
	}
}
