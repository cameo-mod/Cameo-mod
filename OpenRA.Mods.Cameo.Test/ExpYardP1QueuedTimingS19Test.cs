#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using Part = OpenRA.Mods.CA.Traits.SiteDefenceValue.Part;
using Threat = OpenRA.Mods.CA.Traits.ExpYardP1RefineryCA.Threat;

namespace OpenRA.Mods.Cameo.Test
{
	// S19-R2 (Orchestrator S19 triage 39c3f57a; review Fable): a queued defence protects an expansion site only if its predicted finish (the wait behind the items
	// ahead of it in its queue plus its own build time) is before the enemy ETA. The accessor rates it operational / timely committed / planned; only the first two
	// count. A threat still never delays the refinery beyond the A2 hold (A1).
	[TestFixture]
	public sealed class ExpYardP1QueuedTimingS19Test
	{
		[Test]
		public void AQueuedDefenceCountsOnlyIfItFinishesBeforeTheEnemyArrives()
		{
			Assert.That(SiteDefenceValue.QueuedPart(299, 300, 750), Is.EqualTo(Part.TimelyCommitted));
			Assert.That(SiteDefenceValue.QueuedPart(300, 300, 750), Is.EqualTo(Part.Planned), "finishing as the enemy arrives is too late");
			Assert.That(SiteDefenceValue.QueuedPart(500, 300, 750), Is.EqualTo(Part.Planned), "before the refinery is not enough: the enemy ETA decides");
			Assert.That(SiteDefenceValue.QueuedPart(0, 0, 750), Is.EqualTo(Part.Planned), "an enemy already inside the radius: nothing queued is in time");
		}

		[Test]
		public void WithNoEnemyEtaTheRefineryCompletionIsTheDeadline()
		{
			Assert.That(SiteDefenceValue.QueuedPart(749, -1, 750), Is.EqualTo(Part.TimelyCommitted));
			Assert.That(SiteDefenceValue.QueuedPart(750, -1, 750), Is.EqualTo(Part.Planned));
		}

		[Test]
		public void OnlyOperationalAndTimelyCommittedCount()
		{
			Assert.That(SiteDefenceValue.Counts(Part.Operational), Is.True);
			Assert.That(SiteDefenceValue.Counts(Part.TimelyCommitted), Is.True);
			Assert.That(SiteDefenceValue.Counts(Part.Planned), Is.False);
		}

		[Test]
		public void TheEnemyEtaIsTheOneTheVerdictUses()
		{
			Assert.That(ExpYardP1RefineryCA.EnemyEta(new Threat(true, 0, 2000, true, 0, 400)), Is.Zero, "visible inside the radius = already here");
			Assert.That(ExpYardP1RefineryCA.EnemyEta(new Threat(true, 0, 0, false, 2000, 400)), Is.EqualTo(400));
			Assert.That(ExpYardP1RefineryCA.EnemyEta(new Threat(true, 0, 0, false, 0, -1)), Is.EqualTo(-1));
		}

		[Test]
		public void PredictedFinishFollowsHowTheQueueProgressesItsItems()
		{
			// Serial: each item waits for everything ahead of it.
			var serial = new ExpYardP1RefineryCA.FinishWalk(ExpYardP1RefineryCA.QueueShape.Serial);
			Assert.That(serial.Next("powr", 600), Is.EqualTo(600));
			Assert.That(serial.Next("gun", 200), Is.EqualTo(800));

			// Parallel (and slot queues): every item progresses at once.
			var parallel = new ExpYardP1RefineryCA.FinishWalk(ExpYardP1RefineryCA.QueueShape.Parallel);
			Assert.That(parallel.Next("powr", 600), Is.EqualTo(600));
			Assert.That(parallel.Next("gun", 200), Is.EqualTo(200));

			// Fable F2: classic parallel shares between distinct names, but a second copy of the same defence runs after the first.
			var classic = new ExpYardP1RefineryCA.FinishWalk(ExpYardP1RefineryCA.QueueShape.ClassicParallel);
			Assert.That(classic.Next("gun", 300), Is.EqualTo(300));
			Assert.That(classic.Next("powr", 600), Is.EqualTo(600), "a different name is not behind the gun");
			Assert.That(classic.Next("gun", 300), Is.EqualTo(600), "the second gun finishes after the first");
			Assert.That(classic.Next("gun", 300), Is.EqualTo(900));
			Assert.That(classic.Next("powr", -5), Is.EqualTo(600), "a negative remaining time counts as 0");
		}

		[Test]
		public void AnUnknownFinishIsNeverTimelyAndBlocksWhatWaitsBehindIt()
		{
			// S20-R1: paused, waiting for placement or cash-short = unknown.
			Assert.That(QueueTimeCA.FinishUnknown(true, false, 0, 5000), Is.True, "paused");
			Assert.That(QueueTimeCA.FinishUnknown(false, true, 0, 5000), Is.True, "finished, waiting for placement");
			Assert.That(QueueTimeCA.FinishUnknown(false, false, 800, 799), Is.True, "the bank does not cover what it still costs");
			Assert.That(QueueTimeCA.FinishUnknown(false, false, 800, 800), Is.False);

			var serial = new ExpYardP1RefineryCA.FinishWalk(ExpYardP1RefineryCA.QueueShape.Serial);
			Assert.That(serial.Next("powr", 100), Is.EqualTo(100));
			Assert.That(serial.Next("gap", 100, true), Is.EqualTo(ExpYardP1RefineryCA.FinishWalk.Unknown));
			Assert.That(serial.Next("gun", 100), Is.EqualTo(ExpYardP1RefineryCA.FinishWalk.Unknown), "a serial queue waits behind the unknown item");

			var parallel = new ExpYardP1RefineryCA.FinishWalk(ExpYardP1RefineryCA.QueueShape.Parallel);
			Assert.That(parallel.Next("gap", 100, true), Is.EqualTo(ExpYardP1RefineryCA.FinishWalk.Unknown));
			Assert.That(parallel.Next("gun", 100), Is.EqualTo(100), "a parallel queue's other items are not behind it");

			var classic = new ExpYardP1RefineryCA.FinishWalk(ExpYardP1RefineryCA.QueueShape.ClassicParallel);
			Assert.That(classic.Next("gun", 100, true), Is.EqualTo(ExpYardP1RefineryCA.FinishWalk.Unknown));
			Assert.That(classic.Next("powr", 100), Is.EqualTo(100), "another name is not behind it");
			Assert.That(classic.Next("gun", 100), Is.EqualTo(ExpYardP1RefineryCA.FinishWalk.Unknown), "the same name waits behind it");

			Assert.That(SiteDefenceValue.QueuedPart(ExpYardP1RefineryCA.FinishWalk.Unknown, -1, int.MaxValue), Is.EqualTo(SiteDefenceValue.Part.Planned));
		}

		[Test]
		public void AnUnstartedItemCountsItsFullBuildTimeScaledForLowPower()
		{
			// S20-R1: the engine keeps RemainingTime = 1 on an unstarted item; QueueTimeCA reads the full build time instead.
			Assert.That(QueueTimeCA.LowPowerScaled(500, false, 200), Is.EqualTo(500));
			Assert.That(QueueTimeCA.LowPowerScaled(500, true, 200), Is.EqualTo(1000));
			Assert.That(QueueTimeCA.LowPowerScaled(-1, false, 100), Is.Zero);

			// Both readers go through the one helper; the A2 walk no longer reads RemainingTimeActual itself.
			var exp = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.ExpYardP1.cs");
			Assert.That(exp, Does.Contain("QueueTimeCA.ItemTicks(q, item, lowPower)"));
			Assert.That(exp, Does.Not.Contain("q.RemainingTimeActual(item)"));
			var ub = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			// Fable 962dfefc F1: the load sum reads the WORK (the item's own RemainingTimeActual), never the sharing-scaled finish of a parallel queue.
			Assert.That(ub, Does.Contain("ticks += QueueTimeCA.WorkTicks(queue, item, lowPower);"));
			Assert.That(ub, Does.Not.Contain("QueueTimeCA.ItemTicks("));
			var qt = Source("mods/CA/Traits/BotModules/BotModuleLogic/QueueTimeCA.cs");
			Assert.That(qt, Does.Contain("return Math.Max(0, item.RemainingTimeActual);"));

			// Fable 962dfefc F2: the engine ParallelProductionQueue runs same-name copies one after another (ClassicParallel shape); only slot queues are
			// own-time only.
			Assert.That(exp, Does.Contain("var shape = q is IHasParallelQueueSlots ? ExpYardP1RefineryCA.QueueShape.Parallel"));
			Assert.That(exp, Does.Contain(": q is ClassicParallelProductionQueue || q is ParallelProductionQueue ? ExpYardP1RefineryCA.QueueShape.ClassicParallel"));
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void ADefenceBehindALongQueueHeadNoLongerProtectsTheSite()
		{
			// Queue: a 600-tick item ahead of a 200-tick turret; enemy predicted in 400 ticks. Pre-S19 the turret's own 200 ticks counted it; now it finishes at 800.
			var finish = 600L + 200L;
			Assert.That(SiteDefenceValue.Counts(SiteDefenceValue.QueuedPart(finish, 400, 750)), Is.False);
			var t = new Threat(true, 0, 0, false, 2000, 400);
			Assert.That(ExpYardP1RefineryCA.TrulyUnsafe(t, ExpYardP1RefineryCA.Friendly(0, 0, 0), 150, 750).Hold, Is.True, "the late turret is not friendly strength");
			Assert.That(ExpYardP1RefineryCA.TrulyUnsafe(t, ExpYardP1RefineryCA.Friendly(0, 0, 1400), 150, 750).Hold, Is.False, "a timely one would be");
		}
	}
}
