#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;

namespace OpenRA.Mods.Cameo.Test
{
	// UPGRADE-QUEUE-01: the upgrade, add-on, research and promotion queues have their own service that runs before the cash floor. The
	// choice is a pure function (UpgradeServiceCA.Choose) tested here for behaviour; the wiring in the unit builder is pinned in source
	// because there is no headless world fixture.
	[TestFixture]
	public sealed class UpgradeQueueServiceTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Unit() => Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");

		static UpgradeServiceCA.Candidate C(string name, int cost, int weight = 1) => new(name, cost, weight);

		static string Pick(UpgradeServiceCA.Candidate[] items, bool paused = false, params string[] excluded)
		{
			var i = UpgradeServiceCA.Choose(items, new HashSet<string>(excluded), paused);
			return i < 0 ? null : items[i].Name;
		}

		[Test]
		public void FreeItemsComeFirstWhateverTheWeightTheBankOrThePauseVote()
		{
			var items = new[] { C("big", 500, 9), C("promo", 0, 1), C("small", 50, 5) };
			Assert.That(Pick(items), Is.EqualTo("promo"));
			Assert.That(Pick(items, paused: true), Is.EqualTo("promo"));
		}

		[Test]
		public void PaidItemsAreStartedWhateverTheBankAndOnlyAPauseVoteHoldsThem()
		{
			var items = new[] { C("a", 500, 3), C("b", 200, 1) };
			Assert.That(Pick(items), Is.EqualTo("a"), "no cash floor: the higher-weight item is started even when it is unfunded; OpenRA pays progressively");
			Assert.That(Pick(items, paused: true), Is.Null, "a pause vote holds paid items");
		}

		[Test]
		public void TheOrderIsWeightThenCostThenNameAndUnlistedItemsComeLast()
		{
			Assert.That(Pick(new[] { C("low", 10, 1), C("high", 90, 4) }), Is.EqualTo("high"));
			Assert.That(Pick(new[] { C("dear", 90, 2), C("cheap", 10, 2) }), Is.EqualTo("cheap"));
			Assert.That(Pick(new[] { C("b", 10, 2), C("a", 10, 2) }), Is.EqualTo(Pick(new[] { C("a", 10, 2), C("b", 10, 2) })), "ties do not depend on list order");
			Assert.That(Pick(new[] { C("unlisted", 1, -1), C("listed", 900, 0) }), Is.EqualTo("listed"));
			Assert.That(Pick(new[] { C("unlisted", 1, -1) }), Is.EqualTo("unlisted"), "a table gap never idles the queue");
		}

		[Test]
		public void ATierUnlockingItemGoesFirstThenValueAndCostAndWaitingTimeOnlyBreaksATie()
		{
			var tier = new UpgradeServiceCA.Candidate("tier", 5000, 0, 9000, true);
			Assert.That(Pick(new[] { C("promo", 0, 9), C("heavy", 100, 90), tier }), Is.EqualTo("tier"), "the next tech level first, also over a free item");
			Assert.That(Pick(new[] { tier }, paused: true), Is.Null, "a pause vote still holds a paid tier item");
			Assert.That(Pick(new[] { new UpgradeServiceCA.Candidate("dear", 900, 1, 0, true), new UpgradeServiceCA.Candidate("cheap", 100, 1, 0, true) }),
				Is.EqualTo("cheap"), "inside the tier class: value and cost");
			Assert.That(Pick(new[] { new UpgradeServiceCA.Candidate("old", 500, 1, 10), new UpgradeServiceCA.Candidate("new", 500, 2, 900) }),
				Is.EqualTo("new"), "waiting time never outranks value");
			Assert.That(Pick(new[] { new UpgradeServiceCA.Candidate("new", 500, 2, 900), new UpgradeServiceCA.Candidate("old", 500, 2, 10) }),
				Is.EqualTo("old"), "equal value and cost: the longer wait");
		}

		[Test]
		public void TheServiceHoldsThePointBudgetPerItemAndTellsTheGateWhatUnlocksATier()
		{
			var src = Unit();
			var from = src.IndexOf("void ServeUpgradeQueues(IBot bot)", StringComparison.Ordinal);
			var to = src.IndexOf("void TryBuildOpeningDefense(IBot bot)", from, StringComparison.Ordinal);
			var service = src.Substring(from, to - from);
			Assert.That(service, Does.Contain("var tierUnlock = UpgradeUnlocks(item.Name);"), "from the rules' prerequisites, no name list");
			Assert.That(service, Does.Contain("UpgradeGateAdmits(item.Name, itemCost, tierUnlock)"));
			Assert.That(service, Does.Contain("if (PromoBudget(spender) <= 0)"));
			Assert.That(service, Does.Not.Contain("slots = Math.Min("), "a zero point budget never blocks the queue's other items");
		}

		[Test]
		public void TheTechUpgradeRowsAreDevOnlyAndWrittenOnChange()
		{
			var gate = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.UpgradeGate.cs");
			Assert.That(gate, Does.Contain("techUpgradeLog = new(\"tech_upgrade\");"));
			Assert.That(gate, Does.Contain("if (!DecisionLogOn || (techUpgradeRows.TryGetValue(queueKey, out var last) && last == row))\n\t\t\t\treturn;"), "change only per queue");
			Assert.That(gate, Does.Contain("TechUpgradeRow(queueKey, queueType, tierUnlock ? \"tier_unlock\" : \"ordinary\", item, null);"), "a start repeats no row");
			Assert.That(gate, Does.Contain("if (!DecisionLogOn || item == techPaidItem)\n\t\t\t\treturn;"), "the paid slot row is change only");
			Assert.That(gate, Does.Contain("reason == UpgradeGateCA.OneAtATime ? \"paid_start_in_progress\" : reason"), "the wait names the paid start");
			foreach (var method in new[] { "Queued(", "QueueBegin(", "Held(", "Bid(", "Started(", "QueueEnd(", "PaidSlot(" })
				Assert.That(gate, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid TechUpgrade" + method), method + " is DEV only");
		}

		[Test]
		public void ATierItemRefusedInOneQueueNeverHandsThatQueuesFallbackThePaidStartOfAnother()
		{
			// queue A's tier item was refused by A's own admission (cash, point or unlock), so A chooses its ordinary fallback; queue B admits a tier item
			var a = new[] { C("armor", 500, 9) };
			var b = new[] { C("speed", 100, 5), new UpgradeServiceCA.Candidate("tech", 2000, 1, 0, true) };
			var bids = new[] { a[UpgradeServiceCA.Choose(a, new HashSet<string>(), false)], b[UpgradeServiceCA.Choose(b, new HashSet<string>(), false)] };
			Assert.That(UpgradeServiceCA.BestBid(bids), Is.EqualTo(1), "the later queue's tier item, not the earlier queue's fallback");
			Assert.That(UpgradeServiceCA.BestBid(new[] { C("speed", 100, 5), C("armor", 500, 9) }), Is.EqualTo(1), "no tier bid: value and cost across queues");
			Assert.That(UpgradeServiceCA.BestBid(Array.Empty<UpgradeServiceCA.Candidate>()), Is.EqualTo(-1), "no bid");
		}

		[Test]
		public void APaidItemIsOnlyBidInItsQueueAndStartedAfterTheLastQueue()
		{
			var src = Unit();
			var from = src.IndexOf("void ServeUpgradeQueues(IBot bot)", StringComparison.Ordinal);
			var to = src.IndexOf("void TryBuildOpeningDefense(IBot bot)", from, StringComparison.Ordinal);
			var service = src.Substring(from, to - from);
			Assert.That(service, Does.Match(@"if \(gateOn && candidates\[index\]\.Cost > 0\)\s*\{\s*paidBids\.Add\(\(queue, item2, candidates\[index\]\)\);"),
				"a paid choice is not issued in its queue");
			var bid = service.IndexOf("paidBids.Add(", StringComparison.Ordinal);
			foreach (var refusal in new[] { "CashLedger.AdmitWithoutSaving(queue, item", "if (itemCost > 0 && !runnable)", "!UpgradeGateAdmits(", "if (PromoBudget(spender) <= 0)", "McvPromoGateCA.Verdict.Held" })
				Assert.That(service.IndexOf(refusal, StringComparison.Ordinal), Is.GreaterThan(0).And.LessThan(bid), refusal + " is judged before the bid");

			var lastQueue = service.IndexOf("PromoQueueEnd(promoPoints", StringComparison.Ordinal);
			var decide = service.IndexOf("var best = UpgradeServiceCA.BestBid(", StringComparison.Ordinal);
			Assert.That(decide, Is.GreaterThan(lastQueue), "the bids are decided after the queue loop");
			Assert.That(service.IndexOf("UpgradeGateEnd();", StringComparison.Ordinal), Is.GreaterThan(decide));
			Assert.That(service, Does.Contain("if (bidding && itemCost > 0)"), "one paid bid per queue; free items still fill its slots");
			Assert.That(service.Split("Order.StartProduction(").Length - 1, Is.EqualTo(1), "one issue path");
		}

		[Test]
		public void APaidStartNeedsAProducerThatCanTickIt()
		{
			Assert.That(Unit(), Does.Contain("if (itemCost > 0 && !runnable)"));
			var glue = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.TechUpgrade.cs");
			Assert.That(glue, Does.Contain(".Where(p => p.Actor.Owner == player && !p.Trait.IsTraitDisabled && !p.Trait.IsTraitPaused)"), "a classic queue reads the own producers that can tick");
			Assert.That(glue, Does.Contain("return queue.Actor.TraitsImplementing<Production>().Any(p => !p.IsTraitPaused && p.Info.Produces.Contains(type));"));
			Assert.That(Unit(), Does.Contain("upgradeTickableTypes = null;"), "read again every visit");
		}

		[Test]
		public void AnItemAlreadyInProductionInAnyQueueIsNotStartedAgain()
		{
			var items = new[] { C("a", 10, 5), C("b", 10, 1) };
			Assert.That(Pick(items, false, "a"), Is.EqualTo("b"));
			Assert.That(Pick(items, false, "a", "b"), Is.Null);
		}

		[Test]
		public void ExactTiesAreStableForABotButNotTheSameNameForEveryBot()
		{
			var plans = new[] { C("usabombardament", 0, 1), C("usahold", 0, 1), C("usasearch", 0, 1) };
			var winners = new HashSet<string>();
			for (var seed = 0; seed < 32; seed++)
			{
				var first = plans[UpgradeServiceCA.Choose(plans, new HashSet<string>(), false, seed)].Name;
				Assert.That(plans[UpgradeServiceCA.Choose(plans, new HashSet<string>(), false, seed)].Name, Is.EqualTo(first));
				winners.Add(first);
			}

			Assert.That(winners.Count, Is.GreaterThan(1), "the mutually exclusive free plans are spread over the bots");
		}

		[Test]
		public void TheChoiceIsDeterministic()
		{
			var items = new[] { C("x", 10, 2), C("y", 10, 2), C("z", 0, 1) };
			for (var n = 0; n < 5; n++)
				Assert.That(Pick(items), Is.EqualTo("z"));
		}

		[Test]
		public void TheServiceIsOnByDefaultForTheFourQueueTypesAndAblatable()
		{
			var info = new UnitBuilderBotModuleCAInfo();
			Assert.That(info.UpgradeService, Is.True);
			Assert.That(info.UpgradeServiceQueues, Is.EqualTo(new[] { "Promotions", "Upgrades", "Research", "Addons" }));
			Assert.That(AblationIds.UpgradeService, Is.EqualTo("pq_upgrade_service"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("pq_upgrade_service"));
		}

		[Test]
		public void ClassicNeverRunsTheServiceBecauseItIsGatedOnTheGenericbotSwitch()
		{
			Assert.That(Unit(), Does.Contain("bool UpgradeServiceOn => switchesActive && Info.UpgradeService && !ablateUpgradeService.Off(player, AblationIds.UpgradeService);"));
		}

		[Test]
		public void TheServiceRunsBeforeThePauseVotesAndTheCashFloorAndTheSweepLeavesItsQueuesAlone()
		{
			var src = Unit();
			var tick = src.IndexOf("void IBotTick.BotTick(IBot bot)", StringComparison.Ordinal);
			var service = src.IndexOf("ServeUpgradeQueues(bot);", tick, StringComparison.Ordinal);
			var pause = src.IndexOf("var firstPauseVoter = requestPause.FirstOrDefault(rp =>", tick, StringComparison.Ordinal);
			var floor = src.IndexOf("Info.ProductionMinCashRequirement, cashLean))", tick, StringComparison.Ordinal);
			Assert.That(service, Is.GreaterThan(tick));
			Assert.That(service, Is.LessThan(pause));
			Assert.That(pause, Is.LessThan(floor));
			Assert.That(src, Does.Contain("if (UpgradeServiceOn && Array.IndexOf(Info.UpgradeServiceQueues, Info.UnitQueues[currentQueueIndex]) >= 0)"));
		}

		[Test]
		public void TheServiceUsesTheChoiceFunctionTheGatesAndNoRandomDraw()
		{
			var src = Unit();
			var from = src.IndexOf("void ServeUpgradeQueues(IBot bot)", StringComparison.Ordinal);
			var to = src.IndexOf("void TryBuildOpeningDefense(IBot bot)", from, StringComparison.Ordinal);
			var service = src.Substring(from, to - from);
			Assert.That(service, Does.Contain("UpgradeServiceCA.ChooseBelowLimit(candidates, inProduction, heldByPause"));
			Assert.That(service, Does.Contain("ShouldBuild(item.Name, true, queue.Info.Type)"));
			Assert.That(service, Does.Not.Contain("SpendCommitmentsCA"), "no bank gate: upgrades are always queued and paid progressively");
			Assert.That(service, Does.Not.Contain("bank"));
			Assert.That(service, Does.Contain("rp is not IBotItemAwareUnitCap"));
			Assert.That(service, Does.Not.Contain("IdleUntil"), "no re-check delay: an idle queue is looked at on every visit");
			Assert.That(src, Does.Not.Contain("upgradeCalls"), "no service period");
			Assert.That(service, Does.Not.Contain("Random"));
			Assert.That(service, Does.Not.Contain("ProductionMinCashRequirement"));
			Assert.That(service, Does.Contain("Order.StartProduction(queue.Actor, item2.Name, 1)"));
		}
	}
}
