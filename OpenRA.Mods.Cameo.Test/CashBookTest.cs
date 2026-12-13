#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>CASH-ONE-01 S0: the read side of the one cash owner (CashLedger) and the pure core of the per-tick unpaid book. Nothing here changes a decision.</summary>
	[TestFixture]
	public class CashBookTest
	{
		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[TestCase(0, 0, 0)]
		[TestCase(500, 0, 500)]
		[TestCase(0, 700, 700)]
		[TestCase(1200, 300, 1500)]
		public void BankIsCashPlusResourcesLikeGetCashAndResources(int cash, int resources, int expected)
		{
			// PlayerResources.GetCashAndResources() is `return Cash + Resources;` (engine PlayerResources.cs): the ledger must give the same int.
			Assert.That(CashLedger.Bank(cash, resources), Is.EqualTo(expected));
		}

		[TestCase(0, 0, true)]
		[TestCase(0, 100, false)] // pay-as-you-go: an empty bank cannot pay a price of 100 now (only a price of 0 is free)
		[TestCase(99, 100, false)]
		[TestCase(100, 100, true)]
		[TestCase(101, 100, true)]
		public void CanPayNowIsTheSupportPowerTest(int bank, int cost, bool expected)
		{
			// The slice wrote `cost == 0 || bank >= cost` (and its negation `cost != 0 && bank < cost`) by hand.
			Assert.That(CashLedger.CanPayNow(bank, cost), Is.EqualTo(expected));
			Assert.That(!(cost != 0 && bank < cost), Is.EqualTo(CashLedger.CanPayNow(bank, cost)));
		}

		[Test]
		public void NetIsTheBankLessUnpaidNeverNegative()
		{
			Assert.That(CashLedger.Net(1000, 300), Is.EqualTo(700));
			Assert.That(CashLedger.Net(100, 300), Is.EqualTo(0));
			Assert.That(CashLedger.Net(long.MaxValue, 0), Is.EqualTo(int.MaxValue));
		}

		[Test]
		public void TheScanRunsOncePerSlotPerTick()
		{
			var core = new CashBookCore(4);
			var calls = 0;
			long Scan() { calls++; return 42 + calls; }
			Func<long> scan = Scan;

			Assert.That(core.Unpaid(10, 0, scan), Is.EqualTo(43));
			Assert.That(core.Unpaid(10, 0, scan), Is.EqualTo(43), "same tick, same slot: the cached figure");
			Assert.That(calls, Is.EqualTo(1));
			Assert.That(core.Unpaid(10, 1, scan), Is.EqualTo(44), "another slot scans on its own");
			Assert.That(core.Unpaid(11, 0, scan), Is.EqualTo(45), "a new tick scans again");
			Assert.That(calls, Is.EqualTo(3));
			core.Reset();
			Assert.That(core.Unpaid(11, 0, scan), Is.EqualTo(46), "Reset drops the cached figures, even for the same tick");
		}

		[Test]
		public void TickZeroIsNotAFalseHit()
		{
			var core = new CashBookCore(1);
			var calls = 0;
			Func<long> scan = () => ++calls;
			Assert.That(core.Unpaid(0, 0, scan), Is.EqualTo(1), "a fresh core has cached nothing, tick 0 included");
			Assert.That(core.Unpaid(0, 0, scan), Is.EqualTo(1));
		}

		[Test]
		public void EachScopeMapsToOneExclusion()
		{
			var text = RepoFile("OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/CashBook.cs");
			Assert.That(text, Does.Contain("public enum CashScope { All = 0, ExclUpgrades = 1, ExclBase = 2, ExclUpgradesAndBase = 3 }"));
			Assert.That(text, Does.Contain("public long Unpaid(CashScope scope) => core.Unpaid(self.World.WorldTick, (int)scope, scans[(int)scope]);"));
			Assert.That(text, Does.Not.Contain("string key"), "no free key: the scope is the only cache key (Orchestrator N1)");
			Assert.That(text, Does.Not.Contain("Func<string, bool> exclude)"), "no caller-supplied predicate (Orchestrator N1)");
		}

		[Test]
		public void OrdersNotedInATickLeaveWithTheTick()
		{
			var core = new CashBookCore(1);
			Assert.That(core.OrderedIn(5), Is.EqualTo(0));
			core.NoteOrdered(5, 300);
			core.NoteOrdered(5, 150);
			Assert.That(core.OrderedIn(5), Is.EqualTo(450));
			Assert.That(core.OrderedIn(6), Is.EqualTo(0), "they enter a queue, and so the scan, from the next tick");
			core.NoteOrdered(6, 70);
			Assert.That(core.OrderedIn(6), Is.EqualTo(70), "the first note of a new tick starts from zero");
			Assert.That(core.OrderedIn(5), Is.EqualTo(0));
		}

		[Test]
		public void TheBookIsInstanceStateOnly()
		{
			// Orchestrator ruling (CASH-ONE-01 Q1): no statics, and nothing read from the player or the player index at construction (BotRng had that bug).
			var text = RepoFile("OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/CashBook.cs");
			Assert.That(text, Does.Not.Contain("static readonly"));
			Assert.That(text, Does.Not.Contain("static Dictionary"));
			Assert.That(text, Does.Not.Contain("ClientIndex"));
			Assert.That(text, Does.Not.Contain("PlayerIndex"));
			Assert.That(text, Does.Contain("public CashBook(Actor self)"));
			Assert.That(RepoFile("mods/cameo/ai/ai.yaml"), Does.Contain("\nPlayer:\n\tCashBook:\n"));
		}

		// CASH-ONE-01 S1: the raw reads of the bot's bank have moved onto the ledger in these files. Each step adds its files here.
		static readonly string[] ReadThroughFiles =
		[
			"OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs",
			"OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.ExpYardP1.cs",
			"OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs",
			"OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01Defence.cs",
			"OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01Stages.cs",
			"OpenRA.Mods.CA/Traits/BotModules/BaseBuilderBotModuleCA.cs",
			"OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BaseBuilderOpeningLogCA.cs",
			"OpenRA.Mods.Cameo/Traits/BotModules/BaseRepairBotModule.cs",
			"OpenRA.Mods.Cameo/Traits/DynamicBotInsurance.cs",
			"OpenRA.Mods.CA/Traits/BotModules/UnitBuilderBotModuleCA.cs",
			"OpenRA.Mods.CA/Traits/BotModules/UnitBuilderBotModuleCA.NwPaygo.cs",
			"OpenRA.Mods.CA/Traits/BotModules/UnitBuilderBotModuleCA.CashLiveness.cs",
			"OpenRA.Mods.CA/Traits/BotModules/UnitBuilderBotModuleCA.DecisionLog.cs",
			"OpenRA.Mods.CA/Traits/BotModules/UnitBuilderBotModuleCA.FirstCopyDue.cs",
			"OpenRA.Mods.CA/Traits/BotModules/UnitBuilderBotModuleCA.CashLedgerRow.cs",
			"OpenRA.Mods.CA/Traits/BotModules/UnitBuilderBotModuleCA.HarvesterTarget.cs",
			"OpenRA.Mods.CA/Traits/BotModules/UnitBuilderBotModuleCA.UpgradeGate.cs",
			"OpenRA.Mods.Cameo/Traits/BotModules/ArmyFirstBotModule.cs",
			"OpenRA.Mods.Cameo/Traits/BotModules/SupportPowerSliceBotModule.cs",
			"OpenRA.Mods.Cameo/Traits/BotModules/SupportPowerSliceBotModule.Quota.cs",
			"OpenRA.Mods.Cameo/Traits/BotModules/SupportPowerSliceBotModule.DecisionLog.cs",
			"OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/PowerArbiter.cs",
			"OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/StorageAdmissionObservation.cs",
			"OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.PressureDirector.cs",
			"OpenRA.Mods.Cameo/Traits/BotModules/BotSituation.cs",
			"OpenRA.Mods.Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlRefineryFollow.cs",
			"OpenRA.Mods.Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs",
		];

		[TestCaseSource(nameof(ReadThroughFiles))]
		public void NoRawBankReadIsLeftInAMovedFile(string file)
		{
			var text = RepoFile(file);
			Assert.That(text, Does.Not.Contain(".GetCashAndResources()"), file);
			Assert.That(text, Does.Not.Contain("playerResources.Cash"), file);
			Assert.That(text, Does.Not.Contain("playerResources.Resources"), file);
			Assert.That(text, Does.Not.Contain("playerResources.ResourceCapacity"), file);
			Assert.That(text, Does.Not.Contain("playerResources.Earned"), file);
			Assert.That(text, Does.Not.Contain("playerResources.Spent"), file);
			Assert.That(text, Does.Not.Contain("resources.GetCashAndResources"), file);
			Assert.That(text, Does.Not.Contain(".GiveCash("), file);
			Assert.That(text, Does.Not.Contain("resources.GetCashAndResources"), file);
			Assert.That(text, Does.Not.Contain("resources.Cash + "), file);
			Assert.That(text, Does.Not.Contain("resources.Earned"), file);
			Assert.That(text, Does.Not.Contain("playerResource.Cash"), file);
			Assert.That(text, Does.Not.Contain("playerResources.Cash +"), file);
		}

		// CASH-ONE-01 S2: the unpaid-commitment scans of the unit builder, its upgrade gate, its DEV row and ArmyFirst all go through the player's CashBook.
		static readonly string[] BookFiles =
		[
			"OpenRA.Mods.CA/Traits/BotModules/UnitBuilderBotModuleCA.cs",
			"OpenRA.Mods.CA/Traits/BotModules/UnitBuilderBotModuleCA.UpgradeGate.cs",
			"OpenRA.Mods.CA/Traits/BotModules/UnitBuilderBotModuleCA.CashLedgerRow.cs",
			"OpenRA.Mods.Cameo/Traits/BotModules/ArmyFirstBotModule.cs",
		];

		[TestCaseSource(nameof(BookFiles))]
		public void NoPrivateUnpaidScanIsLeft(string file)
		{
			var text = RepoFile(file);
			Assert.That(text, Does.Not.Contain("SpendCommitmentsCA.UnpaidQueued("), file);
			Assert.That(text, Does.Contain("cashBook."), file);
		}

		[Test]
		public void ArmyFirstKeepsNoCommitmentCacheOfItsOwn()
		{
			var text = RepoFile("OpenRA.Mods.Cameo/Traits/BotModules/ArmyFirstBotModule.cs");
			Assert.That(text, Does.Not.Contain("committedQueued"));
			Assert.That(text, Does.Not.Contain("recordedThisTick"));
			Assert.That(text, Does.Contain("long Committed() => cashBook.Unpaid(CashScope.All) + cashBook.OrderedThisTick;"));
			Assert.That(text, Does.Contain("cashBook.NoteOrdered(cost);"));
			var unit = RepoFile("OpenRA.Mods.CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(unit, Does.Not.Contain("cachedUnpaid"), "the unit figure's own cache fields are gone");
		}
	}
}
