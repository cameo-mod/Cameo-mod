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

namespace OpenRA.Mods.Cameo.Test
{
	// G-REF-2 defect (3) (CONSOLIDATION_MASTER_PLAN_02, M1-b): the REF-1 row was written only on the queue sweep's claim commit, so the episode's
	// ReservedHit and NextBest placements (REFSCAN ep= order rows) had none. The episode path now writes the same DEV row. Source pins read the copies under source/.
	[TestFixture]
	public sealed class RefRowEpisodeTest
	{
		const string Queue = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs";
		const string Search = "mods/CA/Traits/BotModules/BotModuleLogic/RefinerySiteSearch.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheEpisodeEmissionCarriesThePlacedVia()
		{
			var q = Source(Queue);
			Assert.That(q, Does.Contain("RefineryAnchorClaim? claim, ExpansionDemand demand, RefineryPlacedVia placedVia, bool refreshBuildings = true)"));

			var s = Source(Search);
			Assert.That(s, Does.Contain("var placedVia = via ?? (e.HandoffBest0 == c.Cell ? RefineryPlacedVia.ReservedHit : RefineryPlacedVia.NextBest);"));
			Assert.That(s, Does.Contain("qm.EmitEpisodePlacement(bot, e.Queue, e.Item, c.Cell, c.Claim, demand, placedVia);"));
			Assert.That(s, Does.Contain("e.OutstandingVia = placedVia;"));
		}

		[Test]
		public void TheEpisodeClaimWritesTheSameRefOneRowAsTheSweepDevOnly()
		{
			var q = Source(Queue);

			// the commit runs in both flavours, outside the DEV block; the DEV block only logs a committed claim
			const string Commit = "var committed = BaseBuilderQueueEvalCA.CommitRefineryClaimOrPark(law, c, cell, demand);";
			const string Call = "LogEpisodeRefineryRow(item.Item, cell, c, queue, placedVia);";
			var commit = q.IndexOf(Commit, StringComparison.Ordinal);
			var open = q.IndexOf("#if CAMEO_DEV_LOGGING", commit, StringComparison.Ordinal);
			var check = q.IndexOf("if (committed)", open, StringComparison.Ordinal);
			var call = q.IndexOf(Call, open, StringComparison.Ordinal);
			var close = q.IndexOf("#endif", call, StringComparison.Ordinal);
			Assert.That(commit, Is.GreaterThan(0));
			Assert.That(open, Is.GreaterThan(commit));
			Assert.That(check, Is.GreaterThan(open));
			Assert.That(call, Is.GreaterThan(check));
			Assert.That(close, Is.GreaterThan(call));
			Assert.That(q.Substring(open, close - open), Does.Not.Contain("#else"));
			Assert.That(q.Substring(open, close - open), Does.Not.Contain("CommitRefineryClaimOrPark"));

			// the DEV-block scan finds no forbidden call in the manager source
			Assert.That(DevBlockScan.ForbiddenCalls(q), Is.Empty);

			// the row text is the sweep's, with the episode's branch label; an anchor with no resource cells logs -1
			Assert.That(q, Does.Contain("void LogEpisodeRefineryRow(string actorType, CPos cell, RefineryAnchorClaim c, ProductionQueue queue, RefineryPlacedVia placedVia)"));
			Assert.That(q, Does.Contain("var gap = -1;"));
			Assert.That(q, Does.Contain("REF-1 refinery {actorType} at {cell} claims anchor {c.Anchor} field {c.FieldId} tier {c.Tier} gap {gap} branch refinery_episode via {placedVia} yard_id {queue.Actor.ActorID} at tick {world.WorldTick}"));
			Assert.That(q, Does.Not.Contain("NoteEpisodeRefineryClaim"));

			// the helper is inside the DEV symbol: a release build compiles the commit only
			var helper = q.IndexOf("void LogEpisodeRefineryRow(", StringComparison.Ordinal);
			var helperOpen = q.LastIndexOf("#if CAMEO_DEV_LOGGING", helper, StringComparison.Ordinal);
			var helperClose = q.IndexOf("#endif", helper, StringComparison.Ordinal);
			Assert.That(helperOpen, Is.GreaterThanOrEqualTo(0));
			Assert.That(helperClose, Is.GreaterThan(helper));
		}
	}
}
