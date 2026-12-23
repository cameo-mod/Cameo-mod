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
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// HARV-EARLY-SLOT-01 (row harv_topup_slot_01): the order rebuild MCV, harvester, expansion MCV, roll for a top-up slot, and the rules that stay. Text pins; the slot rule is tested in YardRecovery01Test.
	[TestFixture]
	public sealed class HarvEarlySlot01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");
		static string Glue => Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.HarvEarlySlot01.cs");
		static string Builder => Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");

		[Test]
		public void TheEarlyStepRunsAfterTheRebuildAndBeforeTheExpansionMcvAndTheRoll()
		{
			var u = Builder;
			var early = u.IndexOf("TryServeHarvesterEarlySlot(bot);", StringComparison.Ordinal);
			Assert.That(early, Is.GreaterThan(u.IndexOf("if (McvRebuildOn)\n\t\t\t\tTryRebuildMcv(bot);", StringComparison.Ordinal)));
			Assert.That(early, Is.LessThan(u.IndexOf("TryServePaygoRequests(bot);", StringComparison.Ordinal)), "the expansion MCV is served there: the harvester goes first");
			Assert.That(early, Is.LessThan(u.IndexOf("var baseBuilderPause = requestPause", StringComparison.Ordinal)), "the roll runs behind the pause votes");
			Assert.That(Regex.Matches(u, "TryServeHarvesterEarlySlot\\(").Count, Is.EqualTo(1));
		}

		[Test]
		public void OneHarvesterAtATimeAndEveryOldRuleStays()
		{
			var g = Glue;
			Assert.That(g, Does.Contain("if (!HarvTopUpOn || !DepthOn || !RefreshHarvesterCounts() || harvestersQueued > 0)\n\t\t\t\treturn;"), "a factory keeps building units between two harvesters");
			Assert.That(g, Does.Contain("(HarvesterTargetOn && HarvesterOverCap(intent.Name))"), "the over-cap guard");
			Assert.That(g, Does.Contain("(harvestersLive > 0 && YardCashHold())"), "the MCV's cash");

			var h = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.HarvesterTarget.cs");
			var body = h.Substring(h.IndexOf("void ServeHarvesterTarget(IBot bot, bool early)", StringComparison.Ordinal));
			Assert.That(body, Does.Contain("HarvesterPlan.TargetDue(harvestersLive, harvestersQueued, harvesterTarget,"));
			Assert.That(body, Does.Contain("HarvesterPlan.FirstWaits("), "above the plain quota it waits while money is not short, early or not");
			Assert.That(body, Does.Contain("if (pair.Actor.Owner != player || (early && !HarvTopUpFree(queue)))"));
		}

		[Test]
		public void TheNormalStepsNeverUseATopUpSlotForAHarvester()
		{
			Assert.That(Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.HarvesterTarget.cs"), Does.Contain("harvesterServeTick = now;\n\t\t\tServeHarvesterTarget(bot, false);"));
			Assert.That(Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.NwPaygo.cs"), Does.Contain("BuildIntent intent, bool earlyHarvester = false)"));
			Assert.That(Regex.Matches(Glue, "TryStartPaygoRequest\\(bot, intent, true\\)").Count, Is.EqualTo(1));
		}

		[Test]
		public void TheRowIsOffInCodeAndArmedForTheGenericBot()
		{
			Assert.That(new UnitBuilderBotModuleCAInfo().HarvTopUpSlot, Is.False);
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), "\n\t\tHarvTopUpSlot: true\n").Count, Is.EqualTo(1));
			Assert.That(AblationIds.HarvTopUpSlot01, Is.EqualTo("harv_topup_slot_01"));
		}
	}
}
