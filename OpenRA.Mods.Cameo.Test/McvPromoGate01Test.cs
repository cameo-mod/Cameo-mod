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
	// MCV-PROMO-GATE-01 (row mcv_promo_gate_01; PT1217_USER_VS_BOT_01 section 7 row 7; Orchestrator rulings 12-18 Q1 = A, Q2). Pure maths of McvPromoGateCA
	// plus source pins of the glue (the MCV admission, the promotion budget and ruling A in ServeUpgradeQueues, the point read seam).
	[TestFixture]
	public sealed class McvPromoGate01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void AFactoryIsSpareWithTwoProducersOrAnIdleOne()
		{
			Assert.That(McvPromoGateCA.SurplusFactory(0, true), Is.False, "no producer");
			Assert.That(McvPromoGateCA.SurplusFactory(1, false), Is.False, "the only factory has no place free");
			Assert.That(McvPromoGateCA.SurplusFactory(1, true), Is.True);
			Assert.That(McvPromoGateCA.SurplusFactory(2, false), Is.True);
		}

		[Test]
		public void TheArmyLegReadsTheSharedFloor()
		{
			Assert.That(McvPromoGateCA.ArmyAtFloor(false, false, 0, 3000), Is.True, "no army provider: no hold, as the upgrade gate");
			Assert.That(McvPromoGateCA.ArmyAtFloor(true, false, 9000, 3000), Is.False, "no usable snapshot holds");
			Assert.That(McvPromoGateCA.ArmyAtFloor(true, true, 2999, 3000), Is.False);
			Assert.That(McvPromoGateCA.ArmyAtFloor(true, true, 3000, 3000), Is.True);
			Assert.That(McvPromoGateCA.ArmyAtFloor(true, true, 0, -5), Is.True, "a negative floor counts as 0");
		}

		[Test]
		public void TheMcvHoldExitsAfterTheMaxHold()
		{
			Assert.That(McvPromoGateCA.Admit(true, true, -1, 100, 4500), Is.EqualTo(McvPromoGateCA.Verdict.Open));
			Assert.That(McvPromoGateCA.Admit(false, true, -1, 100, 4500), Is.EqualTo(McvPromoGateCA.Verdict.Held), "no clock yet");
			Assert.That(McvPromoGateCA.Admit(true, false, 100, 4599, 4500), Is.EqualTo(McvPromoGateCA.Verdict.Held));
			Assert.That(McvPromoGateCA.Admit(true, false, 100, 4600, 4500), Is.EqualTo(McvPromoGateCA.Verdict.Exit), "decay-or-exit");

			Assert.That(McvPromoGateCA.HeldSince(-1, -1, 50, true), Is.EqualTo(50), "the first held verdict starts the clock");
			Assert.That(McvPromoGateCA.HeldSince(50, -1, 80, true), Is.EqualTo(50), "the clock keeps its start");
			Assert.That(McvPromoGateCA.HeldSince(50, 60, 80, false), Is.EqualTo(-1), "an MCV started after the clock began ends it");
			Assert.That(McvPromoGateCA.HeldSince(50, 40, 80, false), Is.EqualTo(50), "an older MCV start does not");
		}

		[Test]
		public void PointItemsNeverOutnumberThePoints()
		{
			// RCA of game c03a278f: one point, three unlocks ordered on three ticks; the engine cancelled two at the finish.
			Assert.That(McvPromoGateCA.PointBudget(1, 0), Is.EqualTo(1));
			Assert.That(McvPromoGateCA.PointBudget(1, 1), Is.EqualTo(0), "one ordered unlock holds the only point");
			Assert.That(McvPromoGateCA.PointBudget(3, 1), Is.EqualTo(2));
			Assert.That(McvPromoGateCA.PointBudget(1, 3), Is.EqualTo(0), "never negative");
			Assert.That(McvPromoGateCA.PointBudget(0, -2), Is.EqualTo(0));
		}

		[Test]
		public void PrerequisiteKeysSkipNegations()
		{
			Assert.That(McvPromoGateCA.PrerequisiteKey("atreides_promotion_fremen"), Is.EqualTo("atreides_promotion_fremen"));
			Assert.That(McvPromoGateCA.PrerequisiteKey("~atreides_promotion_fremen"), Is.EqualTo("atreides_promotion_fremen"));
			Assert.That(McvPromoGateCA.PrerequisiteKey("!atreides_promotion_fremen"), Is.Null, "a negation unlocks nothing");
			Assert.That(McvPromoGateCA.PrerequisiteKey("~!x"), Is.Null);
			Assert.That(McvPromoGateCA.PrerequisiteKey("~"), Is.Null);
			Assert.That(McvPromoGateCA.PrerequisiteKey(null), Is.Null);
		}

		[Test]
		public void AnUnlockWaitsForAProducerOfItsUnits()
		{
			Assert.That(McvPromoGateCA.UnlockAdmit(true, true, -1, 100, 4500), Is.EqualTo(McvPromoGateCA.Verdict.Open));
			Assert.That(McvPromoGateCA.UnlockAdmit(true, false, -1, 100, 4500), Is.EqualTo(McvPromoGateCA.Verdict.Held), "no barracks for the unlocked infantry");
			Assert.That(McvPromoGateCA.UnlockAdmit(false, false, -1, 100, 4500), Is.EqualTo(McvPromoGateCA.Verdict.Open), "unlocks no unit: cannot be judged, open");
			Assert.That(McvPromoGateCA.UnlockAdmit(true, false, 100, 4600, 4500), Is.EqualTo(McvPromoGateCA.Verdict.Exit), "decay-or-exit");
			Assert.That(AblationIds.McvPromoGate01, Is.EqualTo("mcv_promo_gate_01"));
			Assert.That(McvPromoGateCA.MaxHoldKnob, Is.EqualTo("ub.mcv_gate_max_hold"));
		}

		[Test]
		public void TheGlueIsWired()
		{
			var paygo = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.NwPaygo.cs");
			Assert.That(paygo, Does.Contain("return admits && (!hasYard || !McvPromoGateOn || McvGateAdmits(name));"), "only expansion MCVs; the no-yard rebuild is never held");
			Assert.That(paygo, Does.Contain("if (!admits)\n\t\t\t\tmcvGateHeldSince = -1;"), "F1: a consult the other legs refuse ends the hold clock");

			// MCV_REQUEST_STARVED_01: with one factory the gate asks the slot question of the start (YARD-RECOVERY-01); a slot a harvester took this visit is not free
			var gate = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.McvPromoGate01.cs");
			Assert.That(gate, Does.Contain("onlyFree = McvTopUpOn ? PaygoFreeSlots(queue) > 0 || McvTopUpFree(queue) : !queue.AllQueued().Any();"));
			Assert.That(gate, Does.Contain("McvPromoGateCA.SurplusFactory(producers, onlyFree)"));

			var module = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			// TECH-UPGRADE-01: the point budget holds point items only, so a zero budget never blocks the queue's cash items
			var spends = module.IndexOf("if (spender != null && spender.Spends(item.Name))", StringComparison.Ordinal);
			Assert.That(spends, Is.GreaterThan(0));
			Assert.That(module.IndexOf("if (PromoBudget(spender) <= 0)", StringComparison.Ordinal), Is.GreaterThan(spends), "a point item needs a free point, judged per item");
			Assert.That(module, Does.Not.Contain("slots = Math.Min(slots, PromoBudget(spender));"), "no queue-wide cap");
			Assert.That(module, Does.Not.Contain("if (promoBudget <= 0)"), "committing the last point does not end the slot loop");
			Assert.That(module, Does.Contain("if (verdict == McvPromoGateCA.Verdict.Held)"), "ruling A holds an unlock without a producer");
			Assert.That(module, Does.Contain("candidates.Add(new UpgradeServiceCA.Candidate(item.Name, itemCost, unlockWeight, 0, tierUnlock));"), "the army-mix weight orders the unlocks");
			Assert.That(module, Does.Contain("if (Info.McvPromoGate)\n\t\t\t\tPromoGateIndex(self.World.Map.Rules);"), "the unlock index is built at load");

			var glue = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.McvPromoGate01.cs");
			Assert.That(glue, Does.Contain("promoBudget = McvPromoGateCA.PointBudget(spender.Points, promoCommittedNames.Count);"));
			Assert.That(glue, Does.Contain("upgradeDone.IsUnseen(name)"), "an order the queue has not shown yet holds its point");

			// TECH-UPGRADE-01: the trait charges a point when its own actor produces, so only a queue that actor produces for is a point queue
			Assert.That(glue, Does.Contain("produces = queue.Actor.Info.TraitInfos<ProductionInfo>().Any(p => p.Produces.Contains(queue.Info.Type));"));
			Assert.That(glue, Does.Contain("if (!produces)\n\t\t\t\treturn null;"), "the player actor's upgrade, research and add-on queues cost no point");
			Assert.That(Source("mods/Cameo/Traits/UsePointsOnProduction.cs"), Does.Contain("void INotifyProduction.UnitProduced(Actor self, Actor other, CPos exit)"),
				"the point is charged on production by the actor that carries the trait");
			Assert.That(glue, Does.Contain("if (!promoHeldThisVisit)\n\t\t\t\tpromoHeldSince = -1;"), "F2: a visit that held nothing ends the promo hold clock");
			Assert.That(module, Does.Contain("if (promoOn)\n\t\t\t\tPromoVisitEnd();"));

			var seam = Source("mods/Cameo/Traits/UsePointsOnProduction.cs");
			Assert.That(seam, Does.Contain("int IBotProductionPoints.Points => playerPromotions?.Points ?? 0;"));
			Assert.That(seam, Does.Contain("bool IBotProductionPoints.Spends(string actorName) => spentBy.Count == 0 || spentBy.Contains(actorName);"));
		}
	}
}
