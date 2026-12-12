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

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>RCA_02 (engineer capture): the route-retry memo is cleared on a transport topology change, and the DEV-only timers and
	/// handoff refusal counts add no decision. Source pins; the decision code is unchanged apart from the reset.</summary>
	[TestFixture]
	public sealed class EngCaptureRetry01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file));

		[Test]
		public void RouteRetryMemoIsClearedOnTopologyGenerationChange()
		{
			var engineer = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");
			Assert.That(engineer, Does.Contain("bool RouteRetryHeld(Actor target, ref int retriesThisPass)\n\t\t{\n\t\t\tSyncRouteRetryTopology();"));
			Assert.That(engineer, Does.Contain("var topology = HandoffTopology();\n\t\t\tif (topology == null)\n\t\t\t\treturn;"));
			Assert.That(engineer, Does.Contain("var generation = topology.Generation;"));
			Assert.That(engineer, Does.Not.Contain("HandoffTopology()?.Generation ?? 0"));
			Assert.That(engineer, Does.Contain("if (generation == routeRetryTopologyGeneration)"));
			Assert.That(engineer, Does.Contain("routeRetryTopologyGeneration = generation;\n\t\t\trouteRetry.Clear();"));
		}

		[Test]
		public void TimersAreDevOnlyAndWrapTheUnchangedCore()
		{
			var engineer = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");
			// Release path: the wrapper returns the core result directly.
			Assert.That(engineer, Does.Contain("#else\n\t\t\treturn TryRouteCore(capturer, target, out waypoints, out fullRoute);\n#endif"));
			// DEV path: the timer wraps only the core call, and the recorder is inside the DEV block.
			Assert.That(engineer, Does.Contain("var routed = TryRouteCore(capturer, target, out waypoints, out fullRoute);\n\t\t\tRouteCheckDev("));
			Assert.That(engineer, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\tint routeWindowDev = -1"));
		}

		[Test]
		public void HandoffRefusalReasonsAreCountedOnlyInDev()
		{
			var engineer = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");
			foreach (var reason in new[] { "no_transport_owned", "memo_wait", "no_slot", "constraints_unavailable", "other_landmass", "transport_path_refused" })
			{
				Assert.That(engineer, Does.Contain("\"" + reason + "\""), reason);
			}

			// Every count sits inside a DEV block: the refusal reason is never read by a decision.
			var devStarts = 0;
			var index = 0;
			while ((index = engineer.IndexOf("HandoffRefusedDev(", index, StringComparison.Ordinal)) >= 0)
			{
				var devBefore = engineer.LastIndexOf("#if CAMEO_DEV_LOGGING", index, StringComparison.Ordinal);
				var endBefore = engineer.LastIndexOf("#endif", index, StringComparison.Ordinal);
				Assert.That(devBefore, Is.GreaterThan(endBefore), "HandoffRefusedDev outside a DEV block at " + index);
				devStarts++;
				index++;
			}

			Assert.That(devStarts, Is.GreaterThanOrEqualTo(5));
		}

		/// <summary>RCA_03 / learnables ruling 12-12: the route-retry cap is read through the learned knob, not the fixed prior.</summary>
		[Test]
		public void RouteRetryCapIsALearnedKnob()
		{
			var engineer = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");
			var rules = Source("mods/Cameo/Traits/BotModules/EngineerCaptureRules.cs");
			Assert.That(rules, Does.Contain("LearnedCapKnob = \"engineer.route_retry_cap\""));
			Assert.That(engineer, Does.Contain("RefineryLearn.Resolve(RouteRetryKnobs(), RouteRetryRules.LearnedCapKnob, Info.RouteRetryMaxTicks,"));
			Assert.That(engineer, Does.Contain("RouteRetryRules.Refuse(routeRetry, target.ActorID, world.WorldTick, RouteRetryBaseTicksNow(), RouteRetryMaxTicksNow());"));
			Assert.That(engineer, Does.Contain("tick, RouteRetryBaseTicksNow(), RouteRetryMaxTicksNow());"));
			Assert.That(engineer, Does.Not.Contain("Info.RouteRetryMaxTicks);"));
		}

		/// <summary>RCA_03 / learnables ruling 12-12: the safe-route exposure limit is read through the learned knob; the mode checks stay on the config.</summary>
		[Test]
		public void ExposureLimitIsALearnedKnobAndModeStaysOnConfig()
		{
			var engineer = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");
			var rules = Source("mods/Cameo/Traits/BotModules/EngineerCaptureRules.cs");
			Assert.That(rules, Does.Contain("LearnedExposedKnob = \"engineer.route_exposed_cells\""));
			Assert.That(engineer, Does.Contain("RefineryLearn.Resolve(RouteRetryKnobs(), RouteRetryRules.LearnedExposedKnob, Info.MaxExposedRouteCells,"));
			Assert.That(engineer, Does.Contain("if (exposed > ExposedLimitNow())"));
			Assert.That(engineer, Does.Contain("if (Info.MaxExposedRouteCells < 0)"));
			Assert.That(engineer, Does.Contain("bool RouteBudgetOn => Info.SafeRouteBudget && Info.MaxExposedRouteCells >= 0"));
			Assert.That(engineer, Does.Not.Contain("exposed > Info.MaxExposedRouteCells"));
		}
	}
}
