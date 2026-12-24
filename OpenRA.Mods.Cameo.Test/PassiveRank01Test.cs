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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// PASSIVE-RANK-01 (USER game 3dc39282, t14,500-17,528; row passive_rank_01): in Surplus the passive-income stage S6 is walked directly behind the production
	// cycle S8. Pure tests of the order and source pins of the wiring.
	[TestFixture]
	public sealed class PassiveRank01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Logic = "mods/CA/Traits/BotModules/BotModuleLogic/";

		static int At(System.Collections.Generic.IReadOnlyList<BaseBuildStage> order, BaseBuildStage stage) => order.ToList().IndexOf(stage);

		[Test]
		public void OffIsTheOrderAsBefore()
		{
			Assert.That(BaseBuildTiersCA.Order(false, 3500, false, false), Is.EqualTo(BaseBuildTiersCA.Order(false, 3500)));
			Assert.That(BaseBuildTiersCA.Order(true, 3500, false, false), Is.EqualTo(BaseBuildTiersCA.Order(true, 3500)));
			Assert.That(BaseBuildTiersCA.Order(false, 0, true, false), Is.EqualTo(BaseBuildTiersCA.Order(false, 0, true)));
		}

		[TestCase(false)]
		[TestCase(true)]
		public void OnMovesOnlyS6DirectlyBehindS8(bool sustained)
		{
			var before = BaseBuildTiersCA.Order(sustained, 3500);
			var after = BaseBuildTiersCA.Order(sustained, 3500, false, true);
			Assert.That(after, Is.EquivalentTo(before), "the same ten stages, each once");
			Assert.That(At(after, BaseBuildStage.S6PassiveIncome), Is.EqualTo(At(after, BaseBuildStage.S8ProductionCycle) + 1));
			Assert.That(after.Where(s => s != BaseBuildStage.S6PassiveIncome), Is.EqualTo(before.Where(s => s != BaseBuildStage.S6PassiveIncome)), "nothing else moves");
			foreach (var above in new[] { BaseBuildStage.S1Power, BaseBuildStage.S2ExpansionRefinery, BaseBuildStage.S3Opening, BaseBuildStage.S4AntiRush, BaseBuildStage.S5CoreOnce })
				Assert.That(At(after, above), Is.LessThan(At(after, BaseBuildStage.S8ProductionCycle)), above + " stays above");
		}

		[Test]
		public void TheRefineryPerFieldKeepsItsPlaceAgainstTheProductionCycle()
		{
			var normal = BaseBuildTiersCA.Order(false, 3500, false, true);
			Assert.That(At(normal, BaseBuildStage.S7RefineryPerField), Is.LessThan(At(normal, BaseBuildStage.S8ProductionCycle)), "normal order: the refinery stays above");
			var sustained = BaseBuildTiersCA.Order(true, 3500, false, true);
			Assert.That(At(sustained, BaseBuildStage.S8ProductionCycle), Is.LessThan(At(sustained, BaseBuildStage.S7RefineryPerField)), "SUSTAINED: S8 above S7, as before");
		}

		[Test]
		public void TheProdCapOrderWinsAndHasS6BehindS8Already()
		{
			var order = BaseBuildTiersCA.Order(true, 3500, true, true);
			Assert.That(order, Is.EqualTo(BaseBuildTiersCA.Order(false, 0, true)));
			Assert.That(At(order, BaseBuildStage.S8ProductionCycle), Is.LessThan(At(order, BaseBuildStage.S6PassiveIncome)));
		}

		[Test]
		public void TheWiring()
		{
			var plan = Source(Logic + "BaseBuildPlanCA.cs");
			Assert.That(plan, Does.Contain("foreach (var stage in BaseBuildTiersCA.Order(snapshot.SustainedActive, snapshot.TierLine, snapshot.ProdCapShort, snapshot.PassiveBehind))"));
			Assert.That(plan, Does.Contain("\t\tpublic bool PassiveBehind;\n"), "default false: the order as before");

			var pipeline = Source(Logic + "BaseBuilderQueueManagerCA.Pipeline01.cs");
			var sampled = pipeline.IndexOf("EconGrowthOpen = EconGrowthOpen(),", StringComparison.Ordinal);
			var read = pipeline.IndexOf("PassiveBehind = PassiveRankWaits(),", StringComparison.Ordinal);
			Assert.That(sampled, Is.GreaterThan(0));
			Assert.That(read, Is.GreaterThan(sampled), "read after the economy state was sampled");

			var part = Source(Logic + "BaseBuilderQueueManagerCA.PassiveRank01.cs");
			Assert.That(part, Does.Contain("bool PassiveRankOn => EconStateOn && baseBuilder.PassiveRankArmed && !ablatePassiveRank.Off(player, AblationIds.PassiveRank01);"));
			Assert.That(part, Does.Contain("bool PassiveRankWaits() => PassiveRankOn && EconStateCA.GrowthOpen(baseBuilder.EconMachine.Current.State);"), "only in Surplus");
			Assert.That(AblationIds.PassiveRank01, Is.EqualTo("passive_rank_01"));
			Assert.That(new BaseBuilderBotModuleCAInfo().PassiveRank, Is.False, "code default off");

			var ai = Source("packaging/ai.yaml");
			var generic = ai.IndexOf("BaseBuilderBotModuleCA@generic:", StringComparison.Ordinal);
			const string ArmLine = "\t\tPassiveRank: true\n";
			var arm = ai.IndexOf(ArmLine, StringComparison.Ordinal);
			Assert.That(arm, Is.GreaterThan(generic));
			Assert.That(ai.IndexOf(ArmLine, arm + ArmLine.Length, StringComparison.Ordinal), Is.EqualTo(-1), "armed once");
		}
	}
}
