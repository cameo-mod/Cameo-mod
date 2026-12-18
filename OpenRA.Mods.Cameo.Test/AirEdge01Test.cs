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
	// TACTICS-01 T5 (tac_air_edge): an air strike may take an edge arc round the map when its remembered anti-air cost beats the threat route,
	// after the learned discount. Row off = the threat route only. Source pins; the air cost read is the router's (RegionRouterTest covers it).
	[TestFixture]
	public sealed class AirEdge01Test
	{
		const string States = "mods/CA/Traits/BotModules/Squads/States/AirStatesCA.cs";
		const string Part = "mods/CA/Traits/BotModules/SquadManagerBotModuleCA.AirEdge.cs";
		const string InfoPart = "mods/CA/Traits/BotModules/SquadManagerBotModuleCAInfo.AirEdge.cs";
		const string Ablation = "mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.AirEdge.cs";
		const string Iface = "mods/CA/Traits/BotModules/IBotRouteThreatRouter.cs";
		const string Router = "mods/Cameo/Traits/BotModules/BotSituation.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheEdgeCandidateIsOffByDefaultGatedAndOnlyBesideAThreatRoute()
		{
			var info = Source(InfoPart);
			var doc = Source(States);

			Assert.That(info, Does.Contain("public readonly bool AirEdgeOn = false;"), "off by default until armed in ai.yaml");
			Assert.That(info, Does.Contain("public readonly int AirEdgeBonusPermille = 200;"), "prior 200 permille");
			Assert.That(doc, Does.Contain("owner.SquadManager.AirEdgeOn"), "the switch gates the candidate");
			Assert.That(doc, Does.Contain("strikeRoute != null && strikeRoute.Count > 0"), "an edge arc only competes with a threat route");
			Assert.That(doc, Does.Contain("PreferAirEdge(owner.World.Map.CellContaining(leader.CenterPosition)"));
		}

		[Test]
		public void TheKnobIsLearnedAndBoundedAndTheWaypointBudgetIsFixed()
		{
			var part = Source(Part);

			Assert.That(part, Does.Contain("public const string AirEdgeBonusKnob = \"tac.air_edge_bonus_permille\";"), "rank 388 key");
			Assert.That(part, Does.Contain("RefineryLearn.Resolve(airEdgeKnobs, AirEdgeBonusKnob, Info.AirEdgeBonusPermille, 0, 1000)"), "learned through RefineryLearn, clamped 0-1000");
			Assert.That(part, Does.Contain("public const int AirEdgeWaypoints = 4;"), "order budget");
			Assert.That(part, Does.Not.Contain("QueueOrder("), "the candidate adds no order site (lease pin unchanged)");
		}

		[Test]
		public void TheRouterAnswersTheAirCostAndTheAblationIdIsSet()
		{
			Assert.That(Source(Iface), Does.Contain("int RememberedAirCost(IReadOnlyList<CPos> cells);"));

			var router = Source(Router);
			Assert.That(router, Does.Contain("int IBotRouteThreatRouter.RememberedAirCost(IReadOnlyList<CPos> cells)"));
			Assert.That(router, Does.Contain("RememberedThreatAtRegion(regions, index, true)"), "the air read, each region once");

			Assert.That(Source(Ablation), Does.Contain("public const string AirEdge = \"air_edge\";"));
		}
	}
}
