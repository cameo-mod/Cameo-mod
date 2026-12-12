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
			Assert.That(q, Does.Contain("RefineryAnchorClaim? claim, ExpansionDemand demand, RefineryPlacedVia placedVia)"));

			var s = Source(Search);
			Assert.That(s, Does.Contain("var placedVia = via ?? (e.HandoffBest0 == c.Cell ? RefineryPlacedVia.ReservedHit : RefineryPlacedVia.NextBest);"));
			Assert.That(s, Does.Contain("qm.EmitEpisodePlacement(bot, e.Queue, e.Item, c.Cell, c.Claim, demand, placedVia);"));
			Assert.That(s, Does.Contain("e.OutstandingVia = placedVia;"));
		}

		[Test]
		public void TheEpisodeClaimWritesTheSameRefOneRowAsTheSweepDevOnly()
		{
			var q = Source(Queue);

			// the DEV branch logs only a committed claim; the release branch keeps the commit as before
			Assert.That(q, Does.Contain("#if CAMEO_DEV_LOGGING\n"));
			Assert.That(q, Does.Contain("if (BaseBuilderQueueEvalCA.CommitRefineryClaimOrPark(law, c, cell, demand))"));
			Assert.That(q, Does.Contain("NoteEpisodeRefineryClaim(item.Item, cell, c, queue, placedVia);"));
			Assert.That(q, Does.Contain("_ = BaseBuilderQueueEvalCA.CommitRefineryClaimOrPark(law, c, cell, demand);"));

			// the row text is the sweep's, with the episode's branch label
			Assert.That(q, Does.Contain("void NoteEpisodeRefineryClaim(string actorType, CPos cell, RefineryAnchorClaim c, ProductionQueue queue, RefineryPlacedVia placedVia)"));
			Assert.That(q, Does.Contain("REF-1 refinery {actorType} at {cell} claims anchor {c.Anchor} field {c.FieldId} tier {c.Tier} gap {gap} branch refinery_episode via {placedVia} yard_id {queue.Actor.ActorID} at tick {world.WorldTick}"));

			// the helper and its call are inside the DEV symbol: a release build compiles the commit only
			var helper = q.IndexOf("void NoteEpisodeRefineryClaim(", StringComparison.Ordinal);
			var open = q.LastIndexOf("#if CAMEO_DEV_LOGGING", helper, StringComparison.Ordinal);
			var close = q.IndexOf("#endif", helper, StringComparison.Ordinal);
			Assert.That(open, Is.GreaterThanOrEqualTo(0));
			Assert.That(close, Is.GreaterThan(helper));
		}
	}
}
