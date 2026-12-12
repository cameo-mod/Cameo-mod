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

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// R1 (Orchestrator triage 84fa7c38 + addendum dfa3cb50 section 4): the engine keeps RemainingTime = TotalTime = 1 on an UNSTARTED ProductionItem until it first ticks as the
	/// head of its queue. Three bot readers took that placeholder for a real value. These pins come first and fail on master; the readers then go through ONE forecast class.
	/// </summary>
	[TestFixture]
	public sealed class QueueForecastR1SourceTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void ThePowerGateDoesNotReadAnUnstartedItemAsPayingItsWholeCost()
		{
			// PowerArbiter.QueueHeadCanStart tested RemainingTime == 1 as "unstarted"; for an unstarted pay-as-you-go plant that made costThisFrame the FULL cost, a cash gate on
			// power plants (USER 12-12: no saving, pay as you go). The engine's first Tick of an unstarted item draws nothing; the arbiter now mirrors that.
			var arbiter = Source("mods/CA/Traits/BotModules/BotModuleLogic/PowerArbiter.cs");
			Assert.That(arbiter, Does.Not.Contain("item.RemainingTime == 1 ? 0"));
			Assert.That(arbiter, Does.Contain("QueueForecastCA.CanAdvance(queue, item, resources.GetCashAndResources())"));
		}

		[Test]
		public void TheProdCapRateUsesTheRealBuildTimeOfAnUnstartedHead()
		{
			// An unstarted head has TotalTime 1, so RateMilli(cost, 1) read cost x 1000 per 1000 ticks and inflated the spendable estimate for a whole scan interval.
			var prodCap = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.ProdCap01.cs");
			Assert.That(prodCap, Does.Not.Contain("RateMilli(item.TotalCost, item.TotalTime)"));
			Assert.That(prodCap, Does.Contain("ProdCapCA.RateMilli(item.TotalCost, QueueForecastCA.TotalTicks(q.Trait, item))"));
		}

		[Test]
		public void TheDefenceRecoveryKeepsItsStableProgressKeyNotAForecastTime()
		{
			// ExpansionDefenceRecovery compares Work records for equality only (any change resets its stability clock), so RemainingTime is a progress KEY there, not a time. An unstarted
			// item's engine value is the constant placeholder 1, while its real build time (the forecast value) moves with tech and power modifiers while the item waits: reading the
			// forecast would reset StableSince for a stalled item that did not progress. The key therefore stays the engine field (R1 review note, Code Monkey).
			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("i.Done, i.RemainingTime,"));
			Assert.That(planner, Does.Not.Contain("QueueForecastCA.RemainingTicksRaw"));
		}

		[Test]
		public void TheForecastIsOneStaticReaderNotANewDecisionOwner()
		{
			var forecast = Source("mods/CA/Traits/BotModules/BotModuleLogic/QueueForecastCA.cs");
			Assert.That(forecast, Does.Contain("public static class QueueForecastCA"));
			Assert.That(forecast, Does.Not.Contain("IBotTick"), "a pure reader: no tick, no order, no state");
			Assert.That(forecast, Does.Not.Contain("IssueOrder"));
			Assert.That(forecast, Does.Not.Contain("QueueOrder"));
		}
	}
}
