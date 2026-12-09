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
	// QUEUE-BUSY-02 (ChatGPT S10 triage row 7, R_CHATGPT_S10_FABLE_01 A3; row queue_busy_02): the rescue pick of an empty Building queue takes the useful type, not the cheap one,
	// and a first copy is admitted with the planner's first-copy reserve.
	[TestFixture]
	public sealed class QueueBusy02Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Rescue() => Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.QueueBusy01.cs");

		static QueueBusyCA.RankedCandidate R(string name, bool first, int cost, QueueBusyCA.RescueKind kind) => new(name, first, cost, kind);

		// Power fine (excess 50 >= margin 20), bank 5000 above a reserve of 1000, all weights at the prior.
		static QueueBusyCA.NeedInput Need(int excess = 50, int margin = 20, int bank = 5000, int reserve = 1000, int wPower = 1000, int wProduction = 1000, int wOther = 1000) =>
			new(excess, margin, bank, reserve, wPower, wProduction, wOther);

		static readonly QueueBusyCA.RankedCandidate[] Further =
		{
			R("powr", false, 300, QueueBusyCA.RescueKind.Power),
			R("weap", false, 2000, QueueBusyCA.RescueKind.Production),
			R("dome", false, 1500, QueueBusyCA.RescueKind.Other),
		};

		[Test]
		public void WithPowerFineAndCashIdleTheRescueTakesProductionNotTheCheapPowerPlant()
		{
			// QUEUE-BUSY-01 took the cheapest (the power plant). Now: production 1000, other 500, power 0.
			Assert.That(QueueBusyCA.OrderByNeed(null, Further, Need()).ToArray(), Is.EqualTo(new[] { "weap", "dome", "powr" }));
			Assert.That(QueueBusyCA.PickByNeed(null, Further, Need(), _ => true), Is.EqualTo("weap"));

			// The power plant is still a last resort: the queue is not left empty when nothing else is feasible.
			Assert.That(QueueBusyCA.PickByNeed(null, Further, Need(), n => n == "powr"), Is.EqualTo("powr"));
			Assert.That(QueueBusyCA.PickByNeed(null, Further, Need(), _ => false), Is.Null);
		}

		[Test]
		public void AShortPowerMarginPutsThePowerPlantFirst()
		{
			Assert.That(QueueBusyCA.OrderByNeed(null, Further, Need(excess: 5)).First(), Is.EqualTo("powr"), "power 1000 ties production 1000; the cheaper one wins the tie");
			Assert.That(QueueBusyCA.NeedScore(QueueBusyCA.RescueKind.Power, 300, Need(excess: 5)), Is.EqualTo(1000));
			Assert.That(QueueBusyCA.NeedScore(QueueBusyCA.RescueKind.Power, 300, Need(excess: 20)), Is.EqualTo(0), "at the margin the plant is not needed");
		}

		[Test]
		public void TheProductionNeedFollowsTheCashLeftIdleAboveTheReserve()
		{
			var k = QueueBusyCA.RescueKind.Production;
			Assert.That(QueueBusyCA.NeedScore(k, 2000, Need(bank: 3000)), Is.EqualTo(0), "nothing left above the reserve after paying");
			Assert.That(QueueBusyCA.NeedScore(k, 2000, Need(bank: 4000)), Is.EqualTo(500), "half a copy left idle");
			Assert.That(QueueBusyCA.NeedScore(k, 2000, Need(bank: 5000)), Is.EqualTo(1000));
			Assert.That(QueueBusyCA.NeedScore(k, 2000, Need(bank: 50000)), Is.EqualTo(1000), "capped at one copy");
			Assert.That(QueueBusyCA.NeedScore(k, 0, Need(bank: -5)), Is.EqualTo(0), "no divide by zero, never negative");

			// With little idle cash the steady middle (other 500) outranks production.
			Assert.That(QueueBusyCA.OrderByNeed(null, Further, Need(bank: 3200)).First(), Is.EqualTo("dome"));
		}

		[Test]
		public void TheLearnedWeightsMoveTheOrderAndAZeroWeightOnlyRanksLast()
		{
			Assert.That(QueueBusyCA.OrderByNeed(null, Further, Need(wOther: 3000)).First(), Is.EqualTo("dome"), "other 1500 > production 1000");
			Assert.That(QueueBusyCA.OrderByNeed(null, Further, Need(wProduction: 0, wOther: 0)).ToArray(), Is.EqualTo(new[] { "powr", "dome", "weap" }), "all 0 = the QUEUE-BUSY-01 price order");
			Assert.That(QueueBusyCA.NeedScore(QueueBusyCA.RescueKind.Other, 1, Need(wOther: -7)), Is.EqualTo(0));
			Assert.That(QueueBusyCA.MinNeedWeight, Is.EqualTo(0));
			Assert.That(QueueBusyCA.MaxNeedWeight, Is.EqualTo(3000));
		}

		[Test]
		public void TheMcvWantAndTheFirstCopiesKeepTheirPlaceAndTheirPriceOrder()
		{
			var c = new[]
			{
				R("weap", false, 2000, QueueBusyCA.RescueKind.Production),
				R("tech", true, 1500, QueueBusyCA.RescueKind.Other),
				R("barr", true, 400, QueueBusyCA.RescueKind.Production),
				R("fix", true, 1200, QueueBusyCA.RescueKind.Other),
			};
			Assert.That(QueueBusyCA.OrderByNeed("fix", c, Need()).ToArray(), Is.EqualTo(new[] { "fix", "barr", "tech", "weap" }));

			// The same inputs twice give the same order (no random draw).
			Assert.That(QueueBusyCA.OrderByNeed(null, c, Need()).ToArray(), Is.EqualTo(QueueBusyCA.OrderByNeed(null, c, Need()).ToArray()));
		}

		[Test]
		public void AFirstCopyIsAdmittedWithThePlannersFirstCopyReserveAndOnlyWithTheRow()
		{
			// A3: S5 keeps no reserve, S10 keeps the tier reserve (BaseBuildPlanCA.ReserveFor).
			Assert.That(QueueBusyCA.RescueStage(true, true), Is.EqualTo(BaseBuildStage.S5CoreOnce));
			Assert.That(QueueBusyCA.RescueStage(true, false), Is.EqualTo(BaseBuildStage.S10Fractions));
			Assert.That(QueueBusyCA.RescueStage(false, true), Is.EqualTo(BaseBuildStage.S10Fractions), "row off = QUEUE-BUSY-01");
			Assert.That(BaseBuildPlanCA.ReserveFor(QueueBusyCA.RescueStage(true, true), 1000), Is.EqualTo(0));
			Assert.That(BaseBuildPlanCA.ReserveFor(QueueBusyCA.RescueStage(true, false), 1000), Is.EqualTo(1000));
		}

		[Test]
		public void TheRowIsOffInCodeArmedInTheGenericYamlAndStillRunsThroughThePlannersGates()
		{
			Assert.That(AblationIds.QueueBusy02, Is.EqualTo("queue_busy_02"));
			var info = new BaseBuilderBotModuleCAInfo();
			Assert.That(info.QueueBusyNeedRank, Is.False, "off in code");
			Assert.That(new[] { info.QueueBusyNeedPower, info.QueueBusyNeedProduction, info.QueueBusyNeedOther }, Is.All.EqualTo(1000));

			var r = Rescue();
			Assert.That(r, Does.Contain("bool QueueBusy02On => QueueBusyOn && baseBuilder.QueueBusyNeedRankArmed && !ablateQueueBusy02.Off(player, AblationIds.QueueBusy02);"));
			Assert.That(r, Does.Contain("if (!PipelineFeasible(queue, names, power, snapshot, new BaseBuildCandidate(n, s), out var a) || !PipelineTryClaim(queue, law, a))"),
				"limits, delays, the no-space ban, power and cash still decide; one claim path");
			Assert.That(r, Does.Contain(": QueueBusyCA.Pick(want, candidates, feasible);"), "row off = the QUEUE-BUSY-01 pick");
			Assert.That(r, Does.Contain("RefineryLearn.Resolve(queueBusyKnobs, knob,"), "the weights come through the learned-knob seam");

			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml, Does.Contain("\t\tQueueBusy: true\n\t\t# QUEUE-BUSY-02 (row queue_busy_02)"));
			Assert.That(yaml.Split("\t\tQueueBusyNeedRank: true\n").Length - 1, Is.EqualTo(1));
		}

		[Test]
		public void TheThreeWeightsAreRegisteredLearnables()
		{
			var registry = Source("packaging/learnables.yaml");
			foreach (var (key, rank, knob) in new[] { ("need_power", 69, "QueueBusyNeedPower"), ("need_production", 70, "QueueBusyNeedProduction"), ("need_other", 71, "QueueBusyNeedOther") })
			{
				var at = registry.IndexOf("\n    queue_busy." + key + ":\n", StringComparison.Ordinal);
				Assert.That(at, Is.GreaterThanOrEqualTo(0), key);
				var row = registry.Substring(at, Math.Min(1400, registry.Length - at));
				Assert.That(row, Does.Contain("\n        rank: " + rank + "\n"), key);
				Assert.That(row, Does.Contain("\n        knob: " + knob + "\n"), key);
				Assert.That(row, Does.Contain("bounds: min=0,max=3000,safety_floor=0,unit=permille"), key);
				Assert.That(row, Does.Contain("method: learn_all_v1_four_value_geometric_mean"), key);
			}

			Assert.That(QueueBusyCA.PowerWeightKnob, Is.EqualTo("queue_busy.need_power"));
			Assert.That(QueueBusyCA.ProductionWeightKnob, Is.EqualTo("queue_busy.need_production"));
			Assert.That(QueueBusyCA.OtherWeightKnob, Is.EqualTo("queue_busy.need_other"));
		}
	}
}
