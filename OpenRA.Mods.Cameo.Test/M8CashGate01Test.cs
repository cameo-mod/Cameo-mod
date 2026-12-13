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
	// M8-CASHGATE-01 (USER 12-12: OpenRA is pay-as-you-go, so no cash reserve and no saving target; census M8_CASHGATE_CENSUS_FABLE_01 4dcfe7e9). Four rows, each removes one cash test
	// that could leave a queue idle while money exists: paygo_defence_queue, paygo_upgrade, paygo_opening_defence, paygo_stale_release. These tests pin the pure rules the rows rely on,
	// the wiring of each row (off in code, its own ablation id, row off = the old line) and the registry rows.
	[TestFixture]
	public sealed class M8CashGate01Test
	{
		const string Dir = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// ---- the pure rules ----

		[Test]
		public void WithoutTheLowCashCutS9AndS10StayOpenBelowTheTierLine()
		{
			// Row off (the cut is passed): below the line S10 is shut, and S9 is shut unless a threat was seen.
			Assert.That(BaseBuildTiersCA.Open(BaseBuildStage.S9ExtraDefence, 3500, 100, true, false, false, false), Is.False);
			Assert.That(BaseBuildTiersCA.Open(BaseBuildStage.S10Fractions, 3500, 100, true, false, false, false), Is.False);

			// Row on (the cut is not passed): both are open at any bank.
			Assert.That(BaseBuildTiersCA.Open(BaseBuildStage.S9ExtraDefence, 3500, 100, false, false, false, false), Is.True);
			Assert.That(BaseBuildTiersCA.Open(BaseBuildStage.S10Fractions, 3500, 0, false, false, false, false), Is.True);
		}

		[Test]
		public void TheUpgradeVerdictIsOpenWhenTheCashLegCannotFail()
		{
			// Today: bank - unpaid - reserve below the full cost holds the upgrade.
			Assert.That(UpgradeGateCA.Verdict(2000, 0, false, false, 0, 0, UpgradeGateCA.Affordable(3000, 0, 1500)), Is.EqualTo(UpgradeGateCA.CashFloor));

			// Row on: the affordable figure is long.MaxValue, so the cash leg passes; the other rules are still asked first.
			Assert.That(UpgradeGateCA.Verdict(2000, 0, false, false, 0, 0, long.MaxValue), Is.EqualTo(UpgradeGateCA.Open));
			Assert.That(UpgradeGateCA.Verdict(2000, 1, false, false, 0, 0, long.MaxValue), Is.Not.EqualTo(UpgradeGateCA.Open), "one paid upgrade at a time stays");
			Assert.That(UpgradeGateCA.Verdict(2000, 0, true, true, 100, 3000, long.MaxValue), Is.Not.EqualTo(UpgradeGateCA.Open), "the army floor stays");
		}

		[Test]
		public void AStaleHoldIsReleasedByAgeAloneWhenTheBankCannotFail()
		{
			var since = -1;
			Assert.That(CashLiveness.Released(ref since, true, 0, 750, 0, 3000), Is.False);
			Assert.That(CashLiveness.Released(ref since, true, 750, 750, 0, 3000), Is.False, "today: old enough, but the bank is below the floor");

			since = -1;
			Assert.That(CashLiveness.Released(ref since, true, 0, 750, long.MaxValue, 3000), Is.False, "not old enough yet");
			Assert.That(CashLiveness.Released(ref since, true, 750, 750, long.MaxValue, 3000), Is.True, "row on: age alone releases");
		}

		[Test]
		public void TheOpeningDefenceCapIsAUnitCount()
		{
			Assert.That(UnitBuilderBotModuleCA.OpeningDefenceWanted(0, 3), Is.True);
			Assert.That(UnitBuilderBotModuleCA.OpeningDefenceWanted(2, 3), Is.True);
			Assert.That(UnitBuilderBotModuleCA.OpeningDefenceWanted(3, 3), Is.False);
			Assert.That(UnitBuilderBotModuleCA.OpeningDefenceWanted(0, 0), Is.False, "a learned need of 0 builds none");
			Assert.That(UnitBuilderBotModuleCA.OpeningDefenceNeedMax, Is.EqualTo(12));
		}

		// ---- the wiring ----

		[Test]
		public void TheRowsAreRegisteredAndOffInCode()
		{
			Assert.That(AblationIds.PaygoDefenceQueue, Is.EqualTo("paygo_defence_queue"));
			Assert.That(AblationIds.PaygoUpgrade, Is.EqualTo("paygo_upgrade"));
			Assert.That(AblationIds.PaygoOpeningDefence, Is.EqualTo("paygo_opening_defence"));
			Assert.That(AblationIds.PaygoStaleRelease, Is.EqualTo("paygo_stale_release"));

			var bb = Source(Dir + "BaseBuilderBotModuleCA.cs");
			Assert.That(bb, Does.Contain("public readonly bool PaygoDefenceQueue = false;"));
			Assert.That(bb, Does.Contain("public bool PaygoDefenceQueueArmed => Info.PaygoDefenceQueue && switchesActive;"));

			var ub = Source(Dir + "UnitBuilderBotModuleCA.cs");
			Assert.That(ub, Does.Contain("public readonly bool PaygoUpgrade = false;"));
			Assert.That(ub, Does.Contain("public readonly bool PaygoOpeningDefence = false;"));
			Assert.That(ub, Does.Contain("public readonly bool PaygoStaleRelease = false;"));
			Assert.That(ub, Does.Contain("public readonly int OpeningDefenceNeedUnits = 3;"));

			var m = Source(Dir + "UnitBuilderBotModuleCA.M8CashGate.cs");
			Assert.That(m, Does.Contain("bool PaygoUpgradeOn => switchesActive && Info.PaygoUpgrade && !ablatePaygoUpgrade.Off(player, AblationIds.PaygoUpgrade);"));
			Assert.That(m, Does.Contain("bool PaygoOpeningDefenceOn => switchesActive && Info.PaygoOpeningDefence && !ablatePaygoOpeningDefence.Off(player, AblationIds.PaygoOpeningDefence);"));
			Assert.That(m, Does.Contain("bool PaygoStaleReleaseOn => switchesActive && Info.PaygoStaleRelease && !ablatePaygoStaleRelease.Off(player, AblationIds.PaygoStaleRelease);"));
			Assert.That(m, Does.Contain("\"ub.opening_defence_need\""));

			var q = Source(Dir + "BotModuleLogic/BaseBuilderQueueManagerCA.M8CashGate.cs");
			Assert.That(q, Does.Contain("bool PaygoDefenceQueueOn => baseBuilder.PaygoDefenceQueueArmed && !ablatePaygoDefenceQueue.Off(player, AblationIds.PaygoDefenceQueue);"));
		}

		[Test]
		public void EachRowChangesOneCashTestAndRowOffIsTheOldLine()
		{
			var p = Source(Dir + "BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs");
			Assert.That(p, Does.Contain("LowCashCut = EssentialsOn && !PaygoDefenceQueueOn,"));
			Assert.That(p, Does.Contain("S8CashHold = baseBuilder.S8CashHoldArmed && !baseBuilder.StageAdmissionB5On,"), "the S8 hold exists only while S8 has a cash test");

			var qm = Source(Dir + "BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(qm, Does.Contain("if (PaygoDefenceQueueOn)\n\t\t\t\treturn true;\n\n\t\t\tmobileReserve ??="), "the ratio's low-bank hold is admitted before the bank is read");

			var g = Source(Dir + "UnitBuilderBotModuleCA.UpgradeGate.cs");
			Assert.That(g, Does.Contain("if (PaygoUpgradeOn)\n\t\t\t\tupgradeGateAffordable = long.MaxValue;"));

			var ub = Source(Dir + "UnitBuilderBotModuleCA.cs");
			Assert.That(ub, Does.Contain("if (PaygoOpeningDefenceOn)\n\t\t\t\t{\n\t\t\t\t\tif (!OpeningDefenceWanted(openingDefenceStarted, OpeningDefenceNeed()))\n\t\t\t\t\t\treturn;"));
			Assert.That(ub, Does.Contain("else if (CashLedger.Bank(playerResources) < cost || !baseBuilder.TryCommitOpeningDefenseCost(cost))"), "row off: the old test");

			var c = Source(Dir + "UnitBuilderBotModuleCA.CashLiveness.cs");
			Assert.That(c.Split(new[] { "StaleReleaseBank, Info.StaleHoldSpareCash);" }, StringSplitOptions.None).Length - 1, Is.EqualTo(2), "both stale releases read the row's bank");
			Assert.That(c, Does.Not.Contain("CashLedger.Bank(playerResources), Info.StaleHoldSpareCash"));
			Assert.That(Source(Dir + "UnitBuilderBotModuleCA.M8CashGate.cs"), Does.Contain("long StaleReleaseBank => PaygoStaleReleaseOn ? long.MaxValue : CashLedger.Bank(playerResources);"));
		}

		[Test]
		public void TheRowsAreArmedInTheGenericBlocksOnly()
		{
			var player = MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes;
			foreach (var (trait, keys) in new[]
			{
				("BaseBuilderBotModuleCA@", new[] { "PaygoDefenceQueue" }),
				("UnitBuilderBotModuleCA@", new[] { "PaygoUpgrade", "PaygoOpeningDefence", "PaygoStaleRelease" }),
			})
			{
				var blocks = player.Where(n => n.Key.StartsWith(trait, StringComparison.Ordinal)).ToArray();
				foreach (var key in keys)
				{
					var listed = blocks.Where(b => b.Value.Nodes.Any(x => x.Key == key)).ToArray();
					Assert.That(listed.Length, Is.EqualTo(1), $"{key} is listed in exactly one block");
					Assert.That(listed[0].Key, Is.EqualTo(trait + "generic"));
					Assert.That(listed[0].Value.Nodes.Single(x => x.Key == key).Value.Value, Is.EqualTo("true"));
				}
			}

			var generic = player.Single(n => n.Key == "UnitBuilderBotModuleCA@generic").Value.Nodes;
			Assert.That(generic.Single(x => x.Key == "OpeningDefenceNeedUnits").Value.Value, Is.EqualTo("3"));
		}
	}
}
