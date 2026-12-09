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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// TARGET-PRIO TP-2 S2 item (f) (TP2_S2F_QUOTA_DESIGN_01 9b6bf960, Orchestrator ruling: option A with a FIFO carry). Row tp_quota_fair, off in code.
	[TestFixture]
	public sealed class TargetPrioS2fTest
	{
		const int Quota = 100;
		const int Cost = 80;

		// One bot's tick: the visits in order; returns the admitted squads. used starts at 0 and grows by Cost per admitted plan.
		static int[] Tick(TargetPrioQuotaGate gate, int now, params int[] visits)
		{
			long used = 0;
			return visits.Where(seq =>
			{
				if (!gate.Admit(seq, now, 1, used, Cost, Quota))
					return false;

				used += Cost;
				return true;
			}).ToArray();
		}

		static int[] Queue(TargetPrioQuotaGate gate) => Enumerable.Range(0, gate.CarriedCount).Select(gate.SeqAt).ToArray();

		[Test]
		public void Test52ARefusedSquadIsAdmittedOnTheNextTickEvenOverTheQuota()
		{
			var gate = new TargetPrioQuotaGate();
			Assert.That(Tick(gate, 1, 1, 2), Is.EqualTo(new[] { 1 }), "the first squad always plans; the second is over the quota");
			Assert.That(gate.IsCarried(2), Is.True);

			// Tick 2: squad 3 visits first (the first-squad rule), then the carried squad 2 goes over the quota as the head.
			Assert.That(Tick(gate, 2, 3, 2), Is.EqualTo(new[] { 3, 2 }));
			Assert.That(gate.CarriedCount, Is.Zero);
		}

		[Test]
		public void SeveralRefusedSquadsQueueInFifoOrderWithOneOverQuotaCarryPerTick()
		{
			var gate = new TargetPrioQuotaGate();

			// Tick 1: 1 plans; 2, 4, 3 are refused in that visit order. Same refusal tick, so the queue is by sequence: 2, 3, 4.
			Assert.That(Tick(gate, 1, 1, 2, 4, 3), Is.EqualTo(new[] { 1 }));
			Assert.That(Queue(gate), Is.EqualTo(new[] { 2, 3, 4 }));

			// Tick 2: 5 is first and plans. 4 is not the head: refused, keeps its place. 2 is the head: carried over the quota.
			// 3 is the head now, but this tick's carry is used: refused, keeps its place. 6 is new and goes behind them.
			Assert.That(Tick(gate, 2, 5, 4, 2, 3, 6), Is.EqualTo(new[] { 5, 2 }));
			Assert.That(Queue(gate), Is.EqualTo(new[] { 3, 4, 6 }), "older refusals stay in front of the new one");

			// Tick 3: 7 plans first; then the head 3 is carried; 4 and 6 wait.
			Assert.That(Tick(gate, 3, 7, 6, 4, 3), Is.EqualTo(new[] { 7, 3 }));
			Assert.That(Queue(gate), Is.EqualTo(new[] { 4, 6 }));

			// N carried squads wait at most N ticks.
			Assert.That(Tick(gate, 4, 8, 4, 6), Is.EqualTo(new[] { 8, 4 }));
			Assert.That(Tick(gate, 5, 9, 6), Is.EqualTo(new[] { 9, 6 }));
			Assert.That(gate.CarriedCount, Is.Zero);
		}

		[Test]
		public void ACarriedSquadInsideTheQuotaPlansWithoutUsingTheCarry()
		{
			var gate = new TargetPrioQuotaGate();
			Tick(gate, 1, 1, 2, 3);
			Assert.That(Queue(gate), Is.EqualTo(new[] { 2, 3 }));

			// Tick 2: 3 visits first (inside the quota, the first plan), then 2 is the head and is carried over the quota.
			Assert.That(Tick(gate, 2, 3, 2), Is.EqualTo(new[] { 3, 2 }));
			Assert.That(gate.CarriedCount, Is.Zero);
		}

		[Test]
		public void ASquadThatStopsVisitingLeavesTheQueue()
		{
			var gate = new TargetPrioQuotaGate();
			Tick(gate, 1, 1, 2, 3);
			Assert.That(Queue(gate), Is.EqualTo(new[] { 2, 3 }));

			// Tick 2: squad 3 visits (not the head: refused, keeps its place); squad 2 does not visit.
			Assert.That(Tick(gate, 2, 5, 3), Is.EqualTo(new[] { 5 }));
			Assert.That(Queue(gate), Is.EqualTo(new[] { 2, 3 }));

			// Tick 4: squad 2 (interval 1) has not visited for 3 > 2 x 1 ticks and is pruned, so it never blocks the head; 3 is carried.
			Assert.That(Tick(gate, 4, 6, 3), Is.EqualTo(new[] { 6, 3 }), "3 is the head once 2 is gone");
			Assert.That(gate.IsCarried(2), Is.False);
		}

		[Test]
		public void LeaveTakesASquadWithNothingToPlanOutOfTheQueue()
		{
			var gate = new TargetPrioQuotaGate();
			Tick(gate, 1, 1, 2, 3);
			gate.Leave(2);
			Assert.That(Queue(gate), Is.EqualTo(new[] { 3 }));
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheRowIsOffInCodeAndTheChargeIsTrueToTheWork()
		{
			Assert.That(AblationIds.TargetPrioQuotaFair, Is.EqualTo("tp_quota_fair"));
			Assert.That(Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCAInfo.TargetPrio.cs"), Does.Contain("public readonly bool TargetPrioQuotaFair = false;"));
			Assert.That(Source("packaging/ai.yaml"), Does.Not.Contain("TargetPrioQuotaFair"), "not armed in any bot block");

			var src = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.TargetPrio.cs");
			Assert.That(src, Does.Contain("internal bool TpQuotaFairOn => Info.TargetPrioQuotaFair && TpAllocOn && !ablateTpQuotaFair.Off(Player, AblationIds.TargetPrioQuotaFair);"));

			// F2: the prep is charged on the planning path and on the nothing-to-plan path.
			Assert.That(src.Split("TpChargePrep(now, scanned.Count + count);").Length - 1, Is.EqualTo(2));
			Assert.That(src, Does.Contain("tpQuotaGate.Leave(st.Seq);"));

			// F3 + F4: the gate decides with the row on; the S1 rule is unchanged with it off.
			Assert.That(src, Does.Contain("if (fair ? !tpQuotaGate.Admit(st.Seq, now, interval, tpPairsUsed, cost, Math.Max(1, Info.TargetPrioPairQuota))\n\t\t\t\t: tpPairsUsed > 0 && tpPairsUsed + cost > Math.Max(1, Info.TargetPrioPairQuota))"));

			// F1 true-up: the admission charge (shooters x all seen targets) is replaced by the pairs the plan read.
			Assert.That(src, Does.Contain("st.LastPairs = pairs;"));
			Assert.That(src, Does.Contain("if (fair)\n\t\t\t\ttpPairsUsed = Math.Max(0, tpPairsUsed + st.LastPairs - cost);"));
		}
	}
}
