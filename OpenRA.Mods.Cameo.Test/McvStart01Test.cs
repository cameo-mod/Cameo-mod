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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// MCV-START-01 (playtest 12-09 NW, F5; row mcv_start_01): the due MCV prerequisite is the first S2 candidate, so it takes the next Building-queue slot on the tick
	// its delay ends. Pins: off in code, armed in yaml, its own ablation row, first in S2 and not offered twice; the S2 stage stays ahead of S8 in the walk order.
	[TestFixture]
	public sealed class McvStart01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Trait() => Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");

		static string Stages() => Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01Stages.cs");

		[Test]
		public void TheRowIsOffInCodeAndArmedInYamlOnly()
		{
			Assert.That(Trait(), Does.Contain("public readonly bool McvStart = false;"), "off in code");
			var yaml = Source("packaging/ai.yaml");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(yaml, @"^\t\tMcvStart: true$", System.Text.RegularExpressions.RegexOptions.Multiline).Count,
				Is.EqualTo(1), "armed once, in the genericbot block that carries QueueBusyNeedRank");
		}

		[Test]
		public void TheRowHasItsOwnAblationIdInTheSnakeCaseShape()
		{
			Assert.That(AblationIds.McvStart01, Is.EqualTo("mcv_start_01"));
			Assert.That(AblationIds.McvStart01, Does.Match("^[a-z][a-z0-9]*(_[a-z0-9]+)+$"));
		}

		[Test]
		public void TheDueMcvPrerequisiteLeadsTheS2StageAndIsNotOfferedTwice()
		{
			var stages = Stages();
			var s2 = stages.Substring(stages.IndexOf("IEnumerable<string> PipelineExpansionStage(", StringComparison.Ordinal));
			var first = s2.IndexOf("if (McvStartOn && law != null)", StringComparison.Ordinal);
			var refinery = s2.IndexOf("if (baseBuilder.YardWantsFirstRefinery())", StringComparison.Ordinal);
			Assert.That(first, Is.GreaterThan(0), "the due MCV branch exists in S2");
			Assert.That(first, Is.LessThan(refinery), "it is ahead of the refinery demand (the slot the depot lost behind refineries)");
			Assert.That(s2, Does.Contain("PipelinePlannerWant(law.WantedMcvPrerequisite, buildable, power)"), "the same planner want and power resolution as the rest of the pipeline");
			Assert.That(s2, Does.Contain("PlannerWantsCA.Order(McvStartOn ? null : law.WantedMcvPrerequisite, law.WantedFrontDefence, law.WantedLinkBuilding)"),
				"the S2b loop does not offer the MCV prerequisite a second time");
		}

		[Test]
		public void TheRowIsGatedOnTheTraitThePipelineAndItsAblationLatch()
		{
			var stages = Stages();
			Assert.That(stages, Does.Contain("bool McvStartOn => baseBuilder.McvStartArmed && PipelineOn && !ablateMcvStart.Off(player, AblationIds.McvStart01);"));
			Assert.That(Trait(), Does.Contain("public bool McvStartArmed => Info.McvStart && switchesActive;"));
		}

		[Test]
		public void S2StaysFirstInTheWalkSoTheDepotIsNotBehindS8()
		{
			var tiers = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuildTiersCA.cs");
			var order = tiers.Substring(tiers.IndexOf("SustainedOrder =", StringComparison.Ordinal));
			Assert.That(order.IndexOf("BaseBuildStage.S2ExpansionRefinery", StringComparison.Ordinal),
				Is.LessThan(order.IndexOf("BaseBuildStage.S8ProductionCycle", StringComparison.Ordinal)));
		}
	}
}
