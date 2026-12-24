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
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using State = OpenRA.Mods.CA.Traits.IdleQueueF0CA.QueueState;
using Window = OpenRA.Mods.CA.Traits.UnitBuilderBotModuleCA.UpgradeIdleWindow;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class UpgradeIdleServiceTest
	{
		sealed class Queue
		{
			readonly IdleQueueF0CA.QueueTally tally;
			public readonly Window Ledger = new();

			public Queue(int occurrence = 0)
			{
				tally = new IdleQueueF0CA.QueueTally(7, "Research", occurrence);
				Sample(100);
			}

			public void Sample(int tick, State state = State.EmptyBuildable) => Ledger.SampleQueue(tally, tick, state);

			public void Visit(int tick, Action<Window> observe, bool empty = true)
			{
				Ledger.Begin(empty);
				observe(Ledger);
				Ledger.End(tick);
			}

			public JsonElement Dump()
			{
				var line = BotDecisionLine.Begin("unit_queue_busy", tally.LastTick);
				Ledger.Append(line);
				using var json = JsonDocument.Parse(line.Build());
				var row = json.RootElement.Clone();
				var ticks = row.EnumerateObject().Where(p => p.Name.StartsWith("ticks_", StringComparison.Ordinal)).ToArray();
				Assert.That(ticks.Length, Is.EqualTo(10));
				Assert.That(ticks.Sum(p => p.Value.GetInt32()), Is.EqualTo(tally.EmptyBuildable));
				tally.ResetWindow();
				return row;
			}
		}

		static void Count(JsonElement row, string name, int expected) =>
			Assert.That(row.GetProperty(name).GetInt32(), Is.EqualTo(expected), name);

		[Test]
		public void BusyAtFirstTickCannotExplainTheTail()
		{
			var q = new Queue();
			q.Visit(100, _ => { }, false);
			q.Sample(100);
			Count(q.Dump(), "service_visits", 1);
			q.Sample(150);
			Count(q.Dump(), "ticks_after_last_visit", 50);
		}

		[TestCase(State.EmptyBuildable)]
		[TestCase(State.Busy)]
		[TestCase(State.Disabled)]
		public void FirstVisitAtATickOwnsTheSpanOnlyWhenF0ChargesIt(State end)
		{
			var q = new Queue();
			q.Visit(110, _ => { }, false);
			q.Visit(130, w => w.Gate(UpgradeGateCA.ArmyFloor, false));
			q.Visit(130, w => w.Gate(UpgradeGateCA.CashFloor, false));
			q.Sample(150, end);
			var row = q.Dump();
			Count(row, "ticks_unobserved", end == State.EmptyBuildable ? 10 : 0);
			Count(row, "ticks_held", end == State.EmptyBuildable ? 20 : 0);
			Count(row, "ticks_after_last_visit", end == State.EmptyBuildable ? 20 : 0);
			Count(row, "ticks_unaffordable", 0);
			Count(row, "service_cash", 1);
			q.Sample(160);
			Count(q.Dump(), "ticks_no_visit", end == State.Disabled ? 0 : 10);
		}

		[Test]
		public void SiblingsKeepMixedAndOpaqueSeparate()
		{
			var a = new Queue();
			var b = new Queue(1);
			a.Visit(110, w =>
			{
				w.Gate(UpgradeGateCA.CashFloor, false);
				w.Gate(UpgradeGateCA.OneAtATime, true);
				w.Gate(UpgradeGateCA.OneAtATime, false);
			});
			b.Visit(110, w => w.NoChoice(1));
			a.Sample(120);
			b.Sample(120);
			var row = a.Dump();
			Count(row, "ticks_mixed", 10);
			Count(row, "same_visit_slot_conflicts", 1);
			Count(row, "preexisting_paid_conflicts", 1);
			Count(b.Dump(), "ticks_unknown", 10);
		}

		[TestCase(true)]
		[TestCase(false)]
		public void ZeroCashPaygoIsNeverACashRefusal(bool issued)
		{
			Assert.That(UpgradeGateCA.Affordable(0, 0, 0), Is.Zero);
			Assert.That(UpgradeGateCA.Verdict(500, 0, false, false, 0, 0, long.MaxValue), Is.EqualTo(UpgradeGateCA.Open));
			var q = new Queue();
			q.Visit(120, w =>
			{
				w.Offer(true);
				if (issued)
					w.Issued(true);
				else
					w.NoChoice(1);
			});
			q.Sample(130);
			var row = q.Dump();
			Count(row, "ticks_paygo_bypass_issued", issued ? 20 : 0);
			Count(row, "ticks_bypass_unselected", issued ? 0 : 20);
			Count(row, "ticks_unaffordable", 0);
			Count(row, "bypass_unselected", issued ? 0 : 1);
		}

		[Test]
		public void ExcludedQueuesNeverCreateServiceTalliesAndRemovedQueuesLeaveAfterDump()
		{
			string[] units = ["Research"];
			string[] served = ["Research", "BuildingAddons"];
			Assert.That(UnitBuilderBotModuleCA.ServiceCategory("BuildingAddons", units, served), Is.False);
			Assert.That(UnitBuilderBotModuleCA.ServiceCategory("Research", units, served), Is.True);
			var folder = Path.Combine(AppContext.BaseDirectory, "source", "mods", "CA", "Traits", "BotModules");
			var f0 = File.ReadAllText(Path.Combine(folder, "UnitBuilderBotModuleCA.IdleQueueF0.cs"));
			Assert.That(f0, Does.Contain("queue.Actor.IsDead || queue.Actor.Owner != player"));
			var dump = f0.IndexOf("t.Service?.Append(line)", StringComparison.Ordinal);
			Assert.That(dump, Is.GreaterThanOrEqualTo(0));
			Assert.That(f0.IndexOf("f0Tallies.Remove(queue)", StringComparison.Ordinal), Is.GreaterThan(dump));
		}
	}
}
#endif
