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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class ExpansionYardRefineryHandoffTest
	{
		const string SourceRoot = "source/mods/";

		static string Source(string path) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, SourceRoot, path)).Replace("\r\n", "\n");

		[Test]
		public void FirstCensusSeedsExistingYardsAndLateRegistrationMatchesOneRecentEndedLease()
		{
			var handoff = new ExpansionYardRefineryHandoff();
			Assert.That(handoff.ObserveYards(new[] { new ExpansionYardRefineryHandoff.Yard(10, new CPos(5, 5)) }), Is.Empty,
				"starting yards must not claim an MCV lease");

			handoff.NoteEndedLease(new ExpansionYardRefineryHandoff.Lease(20, new CPos(20, 20), 100));
			handoff.NoteNewYards(Array.Empty<ExpansionYardRefineryHandoff.Yard>(), 100);
			Assert.That(handoff.MatchPending(110, 1, 4, 50), Is.Empty,
				"the lease stays pending until the yard is registered");

			var newYards = handoff.ObserveYards(new[]
			{
				new ExpansionYardRefineryHandoff.Yard(10, new CPos(5, 5)),
				new ExpansionYardRefineryHandoff.Yard(30, new CPos(22, 20)),
			});
			handoff.NoteNewYards(newYards, 120);
			var matches = handoff.MatchPending(120, 1, 4, 50);
			Assert.That(matches, Is.EqualTo(new[]
			{
				new ExpansionYardRefineryHandoff.Match(30, 20, new CPos(20, 20)),
			}));
		}

		[Test]
		public void YardObservedBeforeTheLeaseEndsCanStillMatchOnTheNextVisit()
		{
			var handoff = new ExpansionYardRefineryHandoff();
			handoff.ObserveYards(Array.Empty<ExpansionYardRefineryHandoff.Yard>());
			var newYards = handoff.ObserveYards(new[] { new ExpansionYardRefineryHandoff.Yard(30, new CPos(22, 20)) });
			handoff.NoteNewYards(newYards, 100);
			Assert.That(handoff.MatchPending(100, 1, 4, 50), Is.Empty, "old lease has not ended yet");

			handoff.NoteEndedLease(new ExpansionYardRefineryHandoff.Lease(20, new CPos(20, 20), 110));
			Assert.That(handoff.MatchPending(120, 1, 4, 50), Is.EqualTo(new[]
			{
				new ExpansionYardRefineryHandoff.Match(30, 20, new CPos(20, 20)),
			}));
		}

		[Test]
		public void AmbiguousOrExpiredObservationsDoNotGuessAField()
		{
			var handoff = new ExpansionYardRefineryHandoff();
			handoff.ObserveYards(Array.Empty<ExpansionYardRefineryHandoff.Yard>());
			handoff.NoteEndedLease(new ExpansionYardRefineryHandoff.Lease(1, new CPos(10, 10), 0));
			var twoYards = new[]
			{
				new ExpansionYardRefineryHandoff.Yard(2, new CPos(9, 10)),
				new ExpansionYardRefineryHandoff.Yard(3, new CPos(11, 10)),
			};
			handoff.NoteNewYards(twoYards, 1);
			Assert.That(handoff.MatchPending(1, 1, 3, 10), Is.Empty, "one lease near two new yards is ambiguous");
			Assert.That(handoff.MatchPending(12, 1, 3, 10), Is.Empty, "expired leases and yard observations cannot bind later");
		}

		[Test]
		public void PendingAndFailedPlacementKeepTheYardFieldClaimUntilItIsActuallyServed()
		{
			var handoff = new ExpansionYardRefineryHandoff();
			handoff.Bind(30, 3);
			handoff.PlacementFailed(30, 100);
			handoff.RemoveServedFields(_ => false); // site search failed
			Assert.That(handoff.FieldFor(30), Is.EqualTo(3));
			Assert.That(handoff.ReservedForOtherYard(3, 31), Is.True);

			Assert.That(handoff.PlacementRetriesExhausted(30, 100 + 1499, 2, 1500), Is.False,
				"one failed search does not retire the field during the existing park interval");
			handoff.PlacementCommitted(30); // an actual pending placement resets failures; the field binding remains
			handoff.RemoveServedFields(_ => false);
			Assert.That(handoff.FieldFor(30), Is.EqualTo(3));
			handoff.RemoveServedFields(field => field == 3); // the field is now served
			Assert.That(handoff.FieldFor(30), Is.Null);
		}

		[Test]
		public void RepeatedUnserviceabilityRetiresOnlyAfterTheParkWindow()
		{
			var handoff = new ExpansionYardRefineryHandoff();
			handoff.Bind(30, 3);
			handoff.PlacementFailed(30, 100);
			handoff.PlacementFailed(30, 200);
			Assert.That(handoff.PlacementRetriesExhausted(30, 1699, 2, 1500), Is.False);
			Assert.That(handoff.PlacementRetriesExhausted(30, 1700, 2, 1500), Is.True);

			handoff.PlacementCommitted(30);
			Assert.That(handoff.UnserviceableFor(30, 200, 3000), Is.False);
			Assert.That(handoff.UnserviceableFor(30, 3199, 3000), Is.False);
			Assert.That(handoff.UnserviceableFor(30, 3200, 3000), Is.True);
			Assert.That(handoff.Retire(30), Is.True);
			Assert.That(handoff.FieldFor(30), Is.Null, "ordinary placement may proceed after bounded retirement");
		}

		[Test]
		public void UnboundProducersKeepTheLegacyClaimPathAndBoundProducersCannotFallThrough()
		{
			var provider = Source("CA/Traits/BotModules/IBotExpansionTargetProvider.cs");
			Assert.That(provider, Does.Contain("CPos? RefineryHandoffField(uint producerId) => null;"));
			Assert.That(provider, Does.Contain("bool RefineryClaimMatchesHandoff(uint producerId, RefineryAnchorClaim claim) => true;"));
			Assert.That(provider, Does.Contain("void RefineryHandoffPlacementFailed(uint producerId) { }"));
			Assert.That(provider, Does.Contain("RefineryAnchorClaim? NextRefineryClaim(uint producerId, CPos? near) => NextRefineryClaim(near);"));

			var queue = Source("CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(queue, Does.Contain("var handoffBound = handoffField.HasValue;"));
			Assert.That(queue, Does.Contain("if (handoffBound)"));
			Assert.That(queue, Does.Contain("law.ReleaseRefineryAnchors(demand);\n\t\t\t\t\t\t\t\tdemand.ReservedClaim = null;"),
				"a reservation for another field cannot remain held while this yard is producer-bound");
			Assert.That(queue, Does.Contain("law.NextRefineryClaim(producer.ActorID, near)"));
			Assert.That(queue, Does.Contain("var fallback = law.PollRefineryFallbackSite"));
			Assert.That(queue.IndexOf("if (handoffBound)", StringComparison.Ordinal), Is.LessThan(queue.IndexOf("var fallback = law.PollRefineryFallbackSite", StringComparison.Ordinal)),
				"a bound first refinery must retry its own field rather than consume a general fallback site");

			var planner = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("yardRefineryHandoff.RemoveServedFields(ResourceFieldServed);"));
			Assert.That(planner, Does.Contain("claimFieldId == fieldId.Value"));
			Assert.That(planner, Does.Contain("handoffFieldId >= 0 && ResourceFieldIdForAnchor(i) != handoffFieldId"));
			Assert.That(planner, Does.Contain("yardRefineryHandoff.ReservedForOtherYard(ResourceFieldIdForAnchor(i), producerId)"));

			var search = Source("CA/Traits/BotModules/BotModuleLogic/RefinerySiteSearch.cs");
			Assert.That(search, Does.Contain("law.RefineryHandoffField(queue.Actor.ActorID).HasValue"),
				"newly bound yard producers must use the exact-claim queue path instead of opening a general site-search episode");
			Assert.That(search, Does.Contain("End(e, RefineryEpisodeEnd.Handoff);"),
				"an existing episode yields after its outstanding order resolves");
		}

		[Test]
		public void SiteSearchHandoffIsNotCountedAsAPlacementFailure()
		{
			var facts = new RefineryEpisodeFacts
			{
				End = RefineryEpisodeEnd.Handoff,
				ReadyTick = 100,
				EndTick = 100,
				EverFound = true,
			};

			var classification = RefinerySiteSearchLogic.Classify(in facts);
			Assert.That(classification, Is.EqualTo("handoff"));
			Assert.That(RefinerySiteSearchLogic.GateFailureClass(classification), Is.False);
		}
	}
}
