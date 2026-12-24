#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class PowerTargetTest
	{
		const string Dir = "mods/CA/Traits/BotModules/BotModuleLogic/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static MiniYamlNode PlayerNode(string key) =>
			MiniYaml.FromString(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "mcv_deploy_ai.yaml")).Replace("\r\n", "\n"), "ai")
				.Single(n => n.Key == "Player").Value.Nodes.Single(n => n.Key == key);

		static string FieldOrNull(MiniYamlNode node, string key) => node.Value.Nodes.SingleOrDefault(n => n.Key == key)?.Value.Value?.Trim();

		sealed class LearnedKnobs : IBotLearnedKnobs
		{
			public bool TryResolvePermille(string knob, out int permille)
			{
				permille = knob == PowerArbiter.FactorKnob ? 1500 : knob == PowerArbiter.MarginKnob ? 2000 : 1000;
				return knob == PowerArbiter.FactorKnob || knob == PowerArbiter.MarginKnob;
			}
		}

		[Test]
		public void TargetUsesTheLargerOfRatioAndAdditiveReserveAndClampsSafetyFloors()
		{
			Assert.That(PowerArbiter.TargetSupply(300, 1200, 200), Is.EqualTo(500), "small base uses the +200 reserve");
			Assert.That(PowerArbiter.TargetSupply(4000, 1200, 200), Is.EqualTo(4800), "large base uses 1.20x demand");
			Assert.That(PowerArbiter.TargetSupply(300, 0, -50), Is.EqualTo(300), "factor and margin clamp to their floors");
		}

		[Test]
		public void AcceptedInFlightSupplyIsCountedOnceAndIndivisiblePlantsStopAtTarget()
		{
			var assessment = PowerArbiter.Assess(200, 300, 1200, 200, 200, 300);
			Assert.That(assessment.TargetSupply, Is.EqualTo(500));
			Assert.That(assessment.BelowTarget, Is.True);
			Assert.That(assessment.AdmitsPlant(300), Is.True, "the plant exactly reaches target");
			Assert.That(assessment.AdmitsPlant(301), Is.True, "one indivisible plant may overshoot a remaining gap");
			var atTarget = PowerArbiter.Assess(500, 300, 1200, 200, 300, 300);
			Assert.That(atTarget.AdmitsPlant(1), Is.False, "never order a plant at or above target");
			var stalledPlant = PowerArbiter.Assess(500, 300, 1200, 200, 100, 300);
			Assert.That(stalledPlant.AdmitsPlant(700), Is.False, "a stalled accepted plant reserves the target for ordinary picks");
			Assert.That(stalledPlant.ImmediateShortage(0), Is.True);
			Assert.That(stalledPlant.AdmitsPlant(700, immediateShortageRescue: true), Is.True,
				"a free, progressing rescue queue may cover a real immediate outage");
			Assert.That(PowerArbiter.Assess(0, 0, 1200, 200, 0, 0).AdmitsPlant(600), Is.True,
				"an indivisible plant can resolve a shortage even when it exceeds the additive reserve");
			Assert.That(PowerArbiter.QueueHeadCanProgress(null, null, null), Is.False);

			var baseBuilder = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(baseBuilder, Does.Contain("readonly HashSet<ProductionQueue> projectedPowerQueues = new();"));
			Assert.That(baseBuilder, Does.Contain("queue.CurrentItem()"));
			Assert.That(baseBuilder, Does.Contain("PowerArbiter.QueueHeadCanProgress(queue, current, playerResources)"));
			Assert.That(baseBuilder, Does.Contain("queue.AllQueued()"), "all accepted queued buildings contribute to projection");
			Assert.That(baseBuilder, Does.Contain("projectedSupply += power.Amount"), "accepted queued plants reserve the target");
			Assert.That(baseBuilder, Does.Contain("immediateSupply += power.Amount"), "only a progressing queue head covers immediate shortage");
			Assert.That(baseBuilder, Does.Contain("immediateDemand -= (long)power.Amount"), "a progressing drain is included in immediate shortage");
			Assert.That(baseBuilder, Does.Contain("A READY item still occupies the queue until placement"));
			Assert.That(baseBuilder, Does.Contain("if (powerTargetOn && projectedPowerQueues.Add(queue))"), "ablation off skips the added queue projection scan");
			Assert.That(baseBuilder, Does.Contain("powerTargetKnobsResolved"), "learned values resolve once after Created callbacks");
			Assert.That(baseBuilder, Does.Contain("powerTargetPlantIssuedThisBotTick"), "duplicate plants are throttled without counting unaccepted orders as supply");
			Assert.That(baseBuilder, Does.Contain("eligiblePowerRescueCoverage = (int)Math.Min(int.MaxValue"), "accepted plant coverage uses a saturating sum");
			Assert.That(Source(Dir + "PowerArbiter.cs"), Does.Contain("record struct ReadyQueueClockKey(uint ProducerId, int QueueIndex, int ItemIndex, string Item)"), "same-producer queues/items have distinct persisted identities");
			// The READY clock is resolved first (a surviving plant keeps its age, a replaced item or a new key starts at this tick) and stored once; no commit ever assigned the tick straight into the queue clock.
			Assert.That(baseBuilder, Does.Contain("readySinceTick = world.WorldTick;"), "a replaced item or a new READY key starts its grace now");
			Assert.That(baseBuilder, Does.Contain("readyPowerQueueSinceTicks[queueKey] = readySinceTick;"), "the resolved start tick is what the queue clock stores");
			Assert.That(baseBuilder, Does.Contain("PowerArbiter.SaveReadyQueueClocks"), "READY grace timestamps use the tested save helper");
			Assert.That(baseBuilder, Does.Contain("PowerArbiter.RestoreReadyQueueClocks"), "READY grace timestamps use the tested load helper");
			Assert.That(baseBuilder, Does.Contain("SaveReadyQueueClocks(ReadyPowerQueueClocksForSave())"), "save reconciles positional clock keys with queue churn since the last bot visit");
			var saveClockMethodStart = baseBuilder.IndexOf("Dictionary<PowerArbiter.ReadyQueueClockKey, int> ReadyPowerQueueClocksForSave()", StringComparison.Ordinal);
			var saveClockMethodEnd = baseBuilder.IndexOf("public bool PowerPlantFitsTarget", saveClockMethodStart, StringComparison.Ordinal);
			var saveClockMethod = baseBuilder.Substring(saveClockMethodStart, saveClockMethodEnd - saveClockMethodStart);
			Assert.That(saveClockMethod, Does.Contain("return refreshedClocks;"));
			Assert.That(saveClockMethod, Does.Not.Contain("readyPowerQueueSinceTicks.Clear()"), "save snapshot must not mutate live clock state");
			Assert.That(saveClockMethod, Does.Not.Contain("readyPowerPlantSinceTicks["), "save snapshot must not mutate live runtime references");
			Assert.That(baseBuilder, Does.Contain("readyPowerPlantSinceTicks.TryGetValue(queued, out var existingReadySinceTick)"), "a surviving item keeps its age if its queue ordinal shifts");
			Assert.That(baseBuilder, Does.Contain("readyPowerQueueItems.TryGetValue(queueKey, out var previousReadyItem) && !ReferenceEquals(previousReadyItem, queued)"), "same-name item replacement resets the live queue grace");
			Assert.That(baseBuilder, Does.Contain("&& powerTargetPlantIssuedThisBotTick"), "accepted plant orders are throttled within a bot visit only");
			Assert.That(baseBuilder, Does.Not.Contain("pendingPowerRescueOrders"), "unaccepted order tokens are never used as rescue coverage");
		}

		[Test]
		public void ABlockedHeadDoesNotCoverImmediateShortage()
		{
			var assessment = PowerArbiter.Assess(450, 400, 1200, 200, 300, 400);
			Assert.That(assessment.BelowTarget, Is.True);
			Assert.That(assessment.ImmediateShortage(100), Is.True);
			var arbiter = Source(Dir + "PowerArbiter.cs");
			Assert.That(arbiter, Does.Contain("item.Started && QueueHeadCanStart(queue, item, resources)"));
			Assert.That(arbiter, Does.Contain("!queue.Enabled || item.Paused || queue.CurrentItem() != item"));
		}

		[Test]
		public void SameProducerQueuesAndReloadDeriveBoundedReadyRescueCoverage()
		{
			var assessment = PowerArbiter.Assess(501, 300, 1200, 200, 100, 300);
			var stalledReady = PowerArbiter.EligibleRescueCoverage(700, ready: true, readyAgeTicks: 31, startableHead: false, readyGraceTicks: 30);
			Assert.That(stalledReady, Is.Zero, "a READY plant that cannot place beyond the grace period stops covering the immediate deficit");

			// Two queues owned by one producer are evaluated by queue identity; a mixed +250/-249 item is net +1.
			var mixedTraitNetPower = 250 + -249;
			Assert.That(PowerArbiter.EligibleRescueCoverage(mixedTraitNetPower, ready: true, readyAgeTicks: 0, startableHead: false, readyGraceTicks: 30), Is.EqualTo(1),
				"coverage uses the candidate's net power rather than gross positive traits");
			var firstQueueReadyCoverage = PowerArbiter.EligibleRescueCoverage(1, ready: true, readyAgeTicks: 0, startableHead: false, readyGraceTicks: 30);
			var secondQueueStalledCoverage = PowerArbiter.EligibleRescueCoverage(700, ready: false, readyAgeTicks: 0, startableHead: false, readyGraceTicks: 30);
			Assert.That(assessment.AdmitsPlant(200, immediateShortageRescue: true, eligiblePlantCoverage: firstQueueReadyCoverage + secondQueueStalledCoverage), Is.True,
				"a READY +1 plant leaves the residual immediate outage eligible for a +200 rescue");

			// Round-trip the actual saved queue clock through MiniYaml, then verify expiry and head replacement identity.
			var oldHead = new PowerArbiter.ReadyQueueClockKey(42, 0, 0, "power_a");
			var anotherQueue = new PowerArbiter.ReadyQueueClockKey(42, 1, 0, "power_a");
			var savedClocks = new Dictionary<PowerArbiter.ReadyQueueClockKey, int> { [oldHead] = 10 };
			var serialized = new List<MiniYamlNode> { PowerArbiter.SaveReadyQueueClocks(savedClocks) }.WriteToString();
			var savedNode = MiniYaml.FromString(serialized, "ready-power-clock-test").Single();
			var restoredClocks = new Dictionary<PowerArbiter.ReadyQueueClockKey, int>();
			PowerArbiter.RestoreReadyQueueClocks(savedNode, restoredClocks);
			Assert.That(restoredClocks[oldHead], Is.EqualTo(10), "the serialized queue/item clock round-trips exactly");
			Assert.That(restoredClocks.ContainsKey(anotherQueue), Is.False, "the same producer's other queue has an independent identity");
			var reloadedWorldTick = 41;
			var loadedReadyAge = reloadedWorldTick - restoredClocks[oldHead];
			var expiredCoverage = PowerArbiter.EligibleRescueCoverage(700, ready: true, readyAgeTicks: loadedReadyAge, startableHead: false, readyGraceTicks: 30);
			Assert.That(assessment.AdmitsPlant(200, immediateShortageRescue: true, eligiblePlantCoverage: expiredCoverage), Is.True,
				"an expired READY plant remains expired after load, so a persistent outage can recover");
			var replacedHead = new PowerArbiter.ReadyQueueClockKey(42, 0, 0, "power_b");
			Assert.That(restoredClocks.ContainsKey(replacedHead), Is.False, "a replacement head in the same queue does not inherit the previous item's clock");
			Assert.That(PowerArbiter.EligibleRescueCoverage(200, ready: false, readyAgeTicks: 0, startableHead: true, readyGraceTicks: 30), Is.EqualTo(200),
				"a current head that can start now contributes only its own output");

			var baseBuilder = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(baseBuilder, Does.Contain("queued == current && !queued.Started"));
			Assert.That(baseBuilder, Does.Contain("queued == current && currentCanProgress"), "progressing head supply is already included in the immediate assessment");
			Assert.That(baseBuilder, Does.Contain("queuedNetPower += power.Amount"), "each item's enabled traits are summed before rescue coverage");
			Assert.That(baseBuilder, Does.Contain("PowerArbiter.EligibleRescueCoverage(netPower, true, readyAge"));
			Assert.That(baseBuilder, Does.Contain("ReadySinceTick"), "saved READY age remains authoritative across reload");
			Assert.That(baseBuilder, Does.Contain("queue.Actor.ActorID, queueIndex, queuedIndex, queued.Item"), "same producer queues and replacement items are keyed independently");
			Assert.That(baseBuilder, Does.Contain("foreach (var queue in queues)"), "coverage is aggregated across every queue, including queues owned by one producer");
		}

		[Test]
		public void LearnedKnobsResolveAtRuntimeWithSafePriorFallback()
		{
			var provider = new LearnedKnobs();
			Assert.That(RefineryLearn.Resolve(provider, PowerArbiter.FactorKnob, 1200, 1000, int.MaxValue), Is.EqualTo(1800));
			Assert.That(RefineryLearn.Resolve(provider, PowerArbiter.MarginKnob, 200, 0, int.MaxValue), Is.EqualTo(400));
			Assert.That(RefineryLearn.Resolve(null, PowerArbiter.FactorKnob, 1200, 1000, int.MaxValue), Is.EqualTo(1200));
			Assert.That(RefineryLearn.Resolve(null, PowerArbiter.MarginKnob, 200, 0, int.MaxValue), Is.EqualTo(200));

			var baseBuilder = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(baseBuilder, Does.Contain("RefineryLearn.Resolve(powerTargetKnobs, PowerArbiter.FactorKnob, Info.PowerTargetFactorPermille"));
			Assert.That(baseBuilder, Does.Contain("RefineryLearn.Resolve(powerTargetKnobs, PowerArbiter.MarginKnob, Info.PowerTargetMargin"));
		}

		[Test]
		public void GuardDefaultsOffGenericTemplateArmsAndRegistersAblation()
		{
			var generic = PlayerNode("BaseBuilderBotModuleCA@generic");
			var classic = PlayerNode("BaseBuilderBotModuleCA@classic");
			Assert.That(FieldOrNull(generic, "PowerTargetGuard"), Is.EqualTo("true"));
			Assert.That(FieldOrNull(generic, "PowerTargetFactorPermille"), Is.EqualTo("1200"));
			Assert.That(FieldOrNull(generic, "PowerTargetMargin"), Is.EqualTo("200"));
			Assert.That(FieldOrNull(classic, "PowerTargetGuard"), Is.Null);

			var info = new BaseBuilderBotModuleCAInfo();
			Assert.That(info.PowerTargetGuard, Is.False);
			Assert.That(info.PowerTargetFactorPermille, Is.EqualTo(1200));
			Assert.That(info.PowerTargetMargin, Is.EqualTo(200));
			Assert.That(AblationIds.PowerTargetGuard, Is.EqualTo("power_target_guard"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain(AblationIds.PowerTargetGuard));
			Assert.That(Source(Dir + "BaseBuilderQueueManagerCA.cs"), Does.Contain("baseBuilder.PowerPlantFitsTarget(actor, immediateShortageRescue:"));
			Assert.That(Source(Dir + "BaseBuilderQueueManagerCA.cs"), Does.Contain("baseBuilder.PowerPlantFitsTarget(item, immediateShortageRescue:"),
				"the actual selected item may rescue an immediate shortage after the legacy gates");
			var pipeline = Source(Dir + "BaseBuilderQueueManagerCA.Pipeline01.cs");
			Assert.That(pipeline, Does.Contain("baseBuilder.PowerAllowsPick(queue, start, start == info ? null : info)"));
			Assert.That(pipeline, Does.Contain("var powerAdmitted = FirstRefineryCashPriority(queue, item, snapshot.Bank, power)\n\t\t\t\t|| baseBuilder.PowerAllowsPick(queue, item, load);"));
			Assert.That(pipeline, Does.Contain("baseBuilder.LogPowerPick(queue, item, pickStage, pickCandidate, load, powerAdmitted)"));
			Assert.That(Source(Dir + "BaseBuilderQueueManagerCA.Power.cs"), Does.Contain("PowerAssessment.ImmediateExcess"));
			Assert.That(Source(Dir + "BaseBuilderQueueManagerCA.Power.cs"), Does.Contain("PowerAssessment.ImmediateShortage(minimumExcessPower)"));
		}

		[Test]
		public void OpeningMarginDropsAdditiveReserveAndCountsTheNextOpeningBuilding()
		{
			// The g06/g13 Ordos openings both asked for windtrap #2 while barracks #1 was next.
			Assert.That(PowerArbiter.HardFloorAtOrBelow(100, 0, 1200, 200), Is.True, "the old +200 floor asks for another plant");
			Assert.That(PowerArbiter.HardFloorAtOrBelow(100, 0, 1200, 0, 0), Is.False, "opening with a zero-drain barracks does not");
			Assert.That(PowerArbiter.HardFloorTarget(25, 1200, 0, 0), Is.EqualTo(30), "a 25-unit next-building drain is included at 1.2x");
		}

		[Test]
		public void OpeningMarginIsGenericOnlyAndDefaultsOff()
		{
			var ai = MiniYaml.FromString(Source("packaging/ai.yaml"), "ai");
			var player = ai.Single(n => n.Key == "Player").Value.Nodes;
			string Field(string key, string field) => FieldOrNull(player.Single(n => n.Key == key), field);
			Assert.That(Field("BaseBuilderBotModuleCA@generic", "OpeningPowerMargin01"), Is.EqualTo("true"));
			Assert.That(Field("BaseBuilderBotModuleCA@classic", "OpeningPowerMargin01"), Is.Null);
			Assert.That(new BaseBuilderBotModuleCAInfo().OpeningPowerMargin01, Is.False);
			Assert.That(AblationIds.OpeningPowerMargin01, Is.EqualTo("opening_power_margin_01"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain(AblationIds.OpeningPowerMargin01));
		}

		[Test]
		public void OpeningMarginPausesForCoverButEndsAtTheYardOrTickLimit()
		{
			const int limit = 20000;
			var ended = BaseBuilderBotModuleCA.OpeningPowerMargin01StageEnded(limit - 1, limit, 1);
			Assert.That(ended, Is.False, "a cover request alone must leave the opening resumable");
			Assert.That(BaseBuilderBotModuleCA.OpeningPowerMargin01TargetForState(25, 1200, 200, false), Is.EqualTo(225));
			Assert.That(BaseBuilderBotModuleCA.OpeningPowerMargin01TargetForState(25, 1200, 200, !ended), Is.EqualTo(30));
			Assert.That(BaseBuilderBotModuleCA.OpeningPowerMargin01StageEnded(limit - 1, limit, 2), Is.True);
			Assert.That(BaseBuilderBotModuleCA.OpeningPowerMargin01StageEnded(limit, limit, 1), Is.True);
		}

		[Test]
		public void OpeningMarginFirstPlantShortcutRunsOnlyOnce()
		{
			Assert.That(BaseBuilderBotModuleCA.OpeningPowerMargin01MayBypassFirstPlant(true, false), Is.True);
			Assert.That(BaseBuilderBotModuleCA.OpeningPowerMargin01MayBypassFirstPlant(true, true), Is.False);
			Assert.That(BaseBuilderBotModuleCA.OpeningPowerMargin01MayBypassFirstPlant(false, false), Is.False);
		}

		[Test]
		public void OpeningMarginFirstPlantStaysDueWhenNoOpeningStepIsLeft()
		{
			// Build 5 smoke B: only a yard stands (+100 power) and every step after Power needs the windtrap, so no step can be built.
			var next = BaseFix01CA.NextRole(BaseFix01CA.StandardOrder(false), role => (false, role == OpeningRole.Power ? 1 : 0), (role, required) => false);
			Assert.That(next, Is.EqualTo(OpeningRole.None));
			Assert.That(PowerArbiter.HardFloorAtOrBelow(100, 0, 1200, 0, 0), Is.False, "the zero margin alone never asks for the plant");
			Assert.That(BaseBuilderBotModuleCA.OpeningPowerMargin01FirstPlantDue(next, 0), Is.True, "no plant owned or queued: the first one stays allowed");
			Assert.That(BaseBuilderBotModuleCA.OpeningPowerMargin01FirstPlantDue(next, 1), Is.False);

			// The power step itself timed out (stuck) with nothing else to build: the same end.
			next = BaseFix01CA.NextRole(BaseFix01CA.StandardOrder(false), role => (role == OpeningRole.Power, 0), (role, required) => true);
			Assert.That(next, Is.EqualTo(OpeningRole.None));
			Assert.That(BaseBuilderBotModuleCA.OpeningPowerMargin01FirstPlantDue(next, 0), Is.True);

			Assert.That(BaseBuilderBotModuleCA.OpeningPowerMargin01FirstPlantDue(OpeningRole.Power, 0), Is.True);
			Assert.That(BaseBuilderBotModuleCA.OpeningPowerMargin01FirstPlantDue(OpeningRole.Power, 1), Is.False);
			Assert.That(BaseBuilderBotModuleCA.OpeningPowerMargin01FirstPlantDue(OpeningRole.Barracks, 0), Is.False);
			Assert.That(Source(Dir + "BaseBuilderQueueManagerCA.Pipeline01.cs"),
				Does.Contain("OpeningPowerMargin01SetContext(null, 0, BaseBuilderBotModuleCA.OpeningPowerMargin01FirstPlantDue(next, plants))"));
		}

		[Test]
		public void OpeningMarginReturnsToTheNormalReserveAfterTheFirstFactory()
		{
			Assert.That(BaseBuilderBotModuleCA.OpeningPowerMargin01TargetForState(25, 1200, 200, false), Is.EqualTo(225));
			Assert.That(BaseBuilderBotModuleCA.OpeningPowerMargin01TargetForState(25, 1200, 200, true), Is.EqualTo(30));
		}
	}
}
