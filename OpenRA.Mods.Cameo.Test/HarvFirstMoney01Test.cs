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
	/// <summary>
	/// HARV-FIRST-MONEY-01 (USER game 3dc39282, 1v1: the harvester target rose to 44 with 19 alive, so a harvester was due all game and took 30 of 66 vehicle-queue items
	/// while the bank rose from 3,000 to 28,000). At or above 2 harvesters per standing refinery a harvester starts first only while money is short.
	/// </summary>
	[TestFixture]
	public sealed class HarvFirstMoney01Test
	{
		const string Dir = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void BelowThePlainQuotaAHarvesterAlwaysStartsFirst()
		{
			Assert.That(HarvesterPlan.FirstWaits(0, 0, 2, 100000, 0, 1500), Is.False, "the first harvester, whatever the bank");
			Assert.That(HarvesterPlan.FirstWaits(1, 0, 2, 100000, 0, 1500), Is.False);
			Assert.That(HarvesterPlan.FirstWaits(8, 1, 10, 100000, 0, 1500), Is.False, "5 refineries, 9 of 10");
		}

		[Test]
		public void AtTheQuotaItWaitsOnlyWhileTheBankCoversTheQueuesAndTheHarvester()
		{
			Assert.That(HarvesterPlan.FirstWaits(10, 0, 10, 9499, 8000, 1500), Is.False, "money is short: the harvester starts first");
			Assert.That(HarvesterPlan.FirstWaits(10, 0, 10, 9500, 8000, 1500), Is.True, "the bank covers both: the slot goes to the army mix");
			Assert.That(HarvesterPlan.FirstWaits(9, 1, 10, 9500, 8000, 1500), Is.True, "queued harvesters count");
			Assert.That(HarvesterPlan.FirstWaits(15, 0, 10, 28511, 9000, 1560), Is.True, "the game: 28,511 banked");
			Assert.That(HarvesterPlan.FirstWaits(12, 0, 10, 277, 5000, 1560), Is.False, "the game at t12,600: 277 banked");
			Assert.That(HarvesterPlan.FirstWaits(10, 0, 10, 0, -5, -5), Is.True, "negative inputs count as zero");
			Assert.That(HarvesterPlan.FirstWaits(0, 0, 0, 0, 0, 0), Is.True, "no refinery: no quota (the target is 0 there and nothing is due)");
		}

		[Test]
		public void TheQuotaIsTwoPerPlainRefineryAndTheFullQuotaPerSpawnerRefinery()
		{
			Assert.That(HarvesterPlan.FirstQuota(0, 0, 4), Is.EqualTo(0));
			Assert.That(HarvesterPlan.FirstQuota(1, 0, 4), Is.EqualTo(2));
			Assert.That(HarvesterPlan.FirstQuota(9, 0, 4), Is.EqualTo(18), "the game's 9 refineries: 18 always first, the rest only while money is short");
			Assert.That(HarvesterPlan.FirstQuota(0, 1, 4), Is.EqualTo(4), "a spawner refinery counts as 4 live, so it is 4 here");

			// Workhorse F1: one spawner refinery (counted 4 live) and one captured plain refinery without a truck: the quota is 6, so the truck is first whatever the bank
			var quota = HarvesterPlan.FirstQuota(1, 1, 4);
			Assert.That(quota, Is.EqualTo(6));
			Assert.That(HarvesterPlan.FirstWaits(4, 0, quota, 100000, 0, 1500), Is.False);
			Assert.That(HarvesterPlan.FirstWaits(5, 0, quota, 100000, 0, 1500), Is.False);
			Assert.That(HarvesterPlan.FirstWaits(6, 0, quota, 100000, 0, 1500), Is.True);
		}

		[Test]
		public void TheWiring()
		{
			var part = Source(Dir + "UnitBuilderBotModuleCA.HarvesterTarget.cs");
			Assert.That(part, Does.Contain("harvesterPlainQuota = HarvesterPlan.FirstQuota(refineries - spawning, spawning, Info.HarvesterTargetPerRefinery);"));
			Assert.That(part.IndexOf("var spawning = ", StringComparison.Ordinal), Is.EqualTo(part.LastIndexOf("var spawning = ", StringComparison.Ordinal)), "the spawner count is read once");
			var due = part.IndexOf("if (!due)\n\t\t\t\treturn;", StringComparison.Ordinal);
			var slot = part.IndexOf("if (best == null)\n\t\t\t\treturn;", StringComparison.Ordinal);
			var waits = part.IndexOf("if (Info.HarvesterFirstOnlyWhileMoneyShort && HarvesterPlan.FirstWaits(harvestersLive, harvestersQueued, harvesterPlainQuota,\n"
				+ "\t\t\t\tCashLedger.Bank(playerResources), queuedRest, Cost(best, bestItem)))\n\t\t\t\treturn;", StringComparison.Ordinal);
			var start = part.IndexOf("bot.QueueOrder(Order.StartProduction(best.Actor, bestItem.Name, 1));", StringComparison.Ordinal);
			Assert.That(due, Is.GreaterThan(0));
			Assert.That(slot, Is.GreaterThan(due));
			Assert.That(waits, Is.GreaterThan(slot), "asked only when a start is due and a slot is free");
			Assert.That(start, Is.GreaterThan(waits), "before the order");
			Assert.That(part, Does.Contain("queuedRest += Math.Max(0, queued.RemainingCost);"), "what the queues still cost, read in the one queue walk");

			var info = new UnitBuilderBotModuleCAInfo();
			Assert.That(info.HarvesterFirstOnlyWhileMoneyShort, Is.True);
		}
	}
}
