#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// LEARN-SIGNAL-PRODUCERS-02.
	[TestFixture]
	public sealed class LearnSignalProducers02Test
	{
		static string Source(string path) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/CA/Traits/BotModules/" + path)).Replace("\r\n", "\n");

		[TestCase(8000, 8000, true)]
		[TestCase(9999, 8000, true)]
		[TestCase(10000, 8000, false)]
		[TestCase(7999, 8000, false)]
		[TestCase(100, 0, false)]
		public void TheHarvesterLookCountsOnlyWhereAQuarterMoreWouldAsk(long live, long demand, bool marginal)
		{
			Assert.That(HarvNormSignalCA.Marginal(live, demand), Is.EqualTo(marginal));
		}

		static int? Window(HarvNormSignalCA signal, long norm, params (uint Id, int Reserved, int AtOneDock, bool Ore)[] refineries)
		{
			int? vote = null;
			for (var i = 0; i < HarvNormSignalCA.Window; i++)
			{
				signal.Begin(norm);
				foreach (var r in refineries)
					signal.Note(r.Id, r.Reserved, r.AtOneDock, r.Ore);

				vote = signal.Vote();
				if (i < HarvNormSignalCA.Window - 1)
					Assert.That(vote, Is.Null, "the window is open");
			}

			return vote;
		}

		[Test]
		public void AnIdleRefineryAsksForMoreAndAWaitForLess()
		{
			var signal = new HarvNormSignalCA();
			Assert.That(Window(signal, 4000, (1, 0, 0, true), (2, 1, 1, true)), Is.EqualTo(1));
			Assert.That(Window(signal, 4000, (1, 2, 2, true), (2, 1, 1, true)), Is.EqualTo(-1));
			Assert.That(Window(signal, 4000, (1, 0, 0, true), (2, 2, 2, true)), Is.EqualTo(0), "both: no sign");
			Assert.That(Window(signal, 4000, (1, 1, 1, true)), Is.EqualTo(0), "neither: no sign");
			Assert.That(Window(signal, 4000, (1, 0, 0, false)), Is.EqualTo(0), "a refinery without ore near it is not idle");
		}

		[Test]
		public void OnlyTrucksAtOneDockAreAWait()
		{
			var signal = new HarvNormSignalCA();
			Assert.That(Window(signal, 4000, (1, 2, 1, true)), Is.EqualTo(0), "one at the dock, one on its way");
			Assert.That(Window(signal, 4000, (1, 3, 1, true)), Is.EqualTo(0), "three docks with one truck each");
			Assert.That(Window(signal, 4000, (1, 2, 2, true)), Is.EqualTo(-1), "two at one dock");
		}

		[Test]
		public void AChangedNormStartsTheWindowAgain()
		{
			var signal = new HarvNormSignalCA();
			for (var i = 0; i < HarvNormSignalCA.Window - 1; i++)
			{
				signal.Begin(4000);
				signal.Note(1, 0, 0, true);
				Assert.That(signal.Vote(), Is.Null);
			}

			signal.Begin(5000);
			signal.Note(1, 0, 0, true);
			Assert.That(signal.Vote(), Is.Null);
		}

		[TestCase(1499, 750, false)]
		[TestCase(1500, 750, true)]
		[TestCase(2000, 750, true)]
		[TestCase(2001, 750, false)]
		public void TheCapacityDecisionCountsOnlyNearTheThreshold(long bank, long reserve, bool marginal)
		{
			// spendable 2000 at factor 500: threshold 1000.
			Assert.That(ProdCapSignalCA.Threshold(2000, 500), Is.EqualTo(1000));
			Assert.That(ProdCapSignalCA.Marginal(bank, reserve, 2000, 500), Is.EqualTo(marginal));
		}

		[TestCase(0, false, false, 1)]
		[TestCase(-5, false, false, 1)]
		[TestCase(100, true, false, 1)]
		[TestCase(1500, false, false, -1)]
		[TestCase(1000, false, false, 0)]
		[TestCase(1500, true, true, 0)]
		[TestCase(1100, true, false, 0)]
		public void TheSecondReadGivesTheSign(long free, bool canBuild, bool canPay, int sign)
		{
			Assert.That(ProdCapSignalCA.Sign(free, 1000, canBuild, canPay), Is.EqualTo(sign));
		}

		static LearnSignal Capacity(params int[] signs)
		{
			var settlement = new ProdCapSettlement();
			var tick = 0;
			foreach (var sign in signs)
			{
				tick += 2000;
				settlement.Start(tick, 750);
				Assert.That(settlement.Due(tick + 749), Is.False);
				Assert.That(settlement.Due(tick + 750), Is.True);
				settlement.Close(tick + 750, sign);
			}

			var rows = new List<LearnSignal>();
			settlement.Collect(new LearnGameEnd(50000, 1), rows, null);
			return rows.Single();
		}

		[Test]
		public void ThreeSignsMakeASignal()
		{
			var two = Capacity(1, 1);
			Assert.That(two.Knob, Is.EqualTo(ProdCapCA.SurplusKnob));
			Assert.That(two.Value, Is.Null);

			var up = Capacity(1, 1, 1, 0);
			Assert.That(up.Value, Is.EqualTo(1d));
			Assert.That(up.Events, Is.EqualTo((3, 0)), "a read without a sign is censored");

			Assert.That(Capacity(-1, -1, -1).Value, Is.EqualTo(-1d));
		}

		[Test]
		public void APendingDecisionIsNotReplacedAndALateReadIsCensored()
		{
			var settlement = new ProdCapSettlement();
			for (var i = 1; i <= 3; i++)
			{
				var tick = i * 2000;
				settlement.Start(tick, 750);
				settlement.Start(tick + 500, 750);
				Assert.That(settlement.Due(tick + 750), Is.True, "the first decision stays");
				settlement.Close(tick + 750 + ProdCapSettlement.GraceTicks + 1, 1);
			}

			var rows = new List<LearnSignal>();
			settlement.Collect(new LearnGameEnd(50000, 1), rows, null);
			Assert.That(rows.Single().Events, Is.EqualTo((0, 0)));
		}

		[Test]
		public void PowerCountsWhyAnEpisodeGaveNoSign()
		{
			var tracker = new PowerSettlement();
			var facts = new PowerSettlement.Facts(740, 500, 100, 1200, 300, 7);

			tracker.Begin(1000, 750, 30, "plant", facts, true);
			tracker.Receipt(1005, "plant", 8, 2, BotQueueTransitionKind.Queued, true, 0);
			Assert.That(tracker.CensoredByReceipt, Is.EqualTo(1), "another producer");
			tracker.Receipt(1006, "plant", 8, 2, BotQueueTransitionKind.Queued, true, 0);
			Assert.That(tracker.CensoredByReceipt, Is.EqualTo(1), "nothing open, nothing counted");

			tracker.Begin(2000, 750, 30, "plant", facts, true);
			tracker.Sample(2001, 740, 400, false);
			Assert.That(tracker.CensoredBySample, Is.EqualTo(1), "the load fell");

			tracker.Begin(3000, 750, 30, "plant", facts, true);
			tracker.Begin(3100, 750, 30, "plant", facts, false);
			Assert.That(tracker.CensoredBySuccessor, Is.EqualTo(1));
			Assert.That(tracker.CensoredAtBegin, Is.EqualTo(1), "not clean");
		}

		[Test]
		public void TheProducersAreWiredAndTheNetLiftLaunchIsNoBarSample()
		{
			var wave = Source("SquadManagerBotModuleCA.WaveCredit.cs");
			Assert.That(wave.IndexOf("if (order.NetLift)\n\t\t\t\treturn;", StringComparison.Ordinal),
				Is.GreaterThan(0).And.LessThan(wave.IndexOf("WaveStartGate(order, seats, arrived);", StringComparison.Ordinal)));

			Assert.That(Source("HarvesterBotModuleCA.HarvValueTarget01.cs"), Does.Contain("LearnValueLook(demand, queued);"));
			Assert.That(Source("HarvesterBotModuleCA.LearnNorm.cs"), Does.Contain("if (host != null && AtDock(h.Actor, host))"));
			Assert.That(Source("BotModuleLogic/BaseBuilderQueueManagerCA.ProdCap01.cs"), Does.Contain("baseBuilder.LearnProdCapLook("));
			Assert.That(Source("BaseBuilderBotModuleCA.PowerSettlement.cs"), Does.Contain("learnProdCap?.Collect(end, into,"));
		}
	}
}
#endif
