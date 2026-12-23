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
	[TestFixture]
	public class Build2ProofRowsTest
	{
		static string Source(string part) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source/mods", part)).Replace("\r\n", "\n");

		[Test]
		public void OrderProbeOnlyAfterAdmissionAndBounded()
		{
			var pipeline = Source("CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs");
			const string tail = "prodCapAccepted = item.Name; prodCapAcceptedTick = world.WorldTick; // A' (DESIGN_02 §3): last accepted start and its tick, carried on the prod_cap line. Observation only.\n#if CAMEO_DEV_LOGGING\n\t\t\tforeach (var observer in PickObservers)\n\t\t\t\tobserver.BuildingOrder(player, world.WorldTick, queue, item.Name, pickCandidate, pickStage.ToString());\n#endif\n\t\t\treturn true;";
			var veto = pipeline.IndexOf("if (!AdmitPlanned(bot, queue, item, pickStage, snapshot.DefenceThreatSeen, pickCandidate != null && pickCandidate != pickName))\n\t\t\t\treturn false;", StringComparison.Ordinal);
			var plant = pipeline.IndexOf("law?.WaitingCrawlPower?.NotePlantOrdered(", StringComparison.Ordinal);
			var cycle = pipeline.IndexOf("lastCycledProduction = pickCandidate;", StringComparison.Ordinal);
			Assert.That(veto, Is.GreaterThanOrEqualTo(0));
			Assert.That(plant, Is.GreaterThan(veto));
			Assert.That(cycle, Is.GreaterThan(plant));
			Assert.That(pipeline.IndexOf(tail, StringComparison.Ordinal), Is.GreaterThan(cycle));
			Assert.That(pipeline.Split("observer.BuildingOrder(").Length, Is.EqualTo(2));
			var dev = Source("Cameo.Dev/AiPlayerTelemetryDev.Coverage.cs");
			Assert.That(dev.Split("AppendShadowVisit(b, owner, tick);").Length, Is.EqualTo(3));
			Assert.That(dev, Does.Contain("pendingBuyers.Count < 64").And.Contain("Math.Min(8, pendingBuyers.Count)")
				.And.Contain("tick - probe.Tick < 150").And.Contain("head == null ? \"unobserved\""));
		}

		[Test]
		public void QuietPassAndPublishedSight()
		{
			const string Root = "Cameo/Traits/BotModules/";
			Assert.That(Source(Root + "ExpansionPlannerBotModule.RefineryFlush.cs"), Does.Contain("flush_pass {micros}us")
				.And.Not.Contain("if (used > 0 || changed != 0)"));
			Assert.That(Source(Root + "BotTeamObservation.cs"), Does.Contain("PublishedSight(uint id, OpenRA.Player member) => board != null && board.IsVisibleTo(id, member);"));
			Assert.That(Source(Root + "BotTeamMemory.cs"), Does.Contain("snapshot.PublishedSight(a.ActorID, member.Player)")
				.And.Contain("work_max={proofWorkMax}").And.Contain("no_sight={proofNoSight}"));
		}
	}
}
