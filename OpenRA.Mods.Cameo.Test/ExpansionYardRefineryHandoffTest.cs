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
			Assert.That(handoff.MatchPending(Array.Empty<ExpansionYardRefineryHandoff.Yard>(), 110, 1, 4, 50), Is.Empty,
				"the lease stays pending until the yard is registered");

			var newYards = handoff.ObserveYards(new[]
			{
				new ExpansionYardRefineryHandoff.Yard(10, new CPos(5, 5)),
				new ExpansionYardRefineryHandoff.Yard(30, new CPos(22, 20)),
			});
			var matches = handoff.MatchPending(newYards, 120, 1, 4, 50);
			Assert.That(matches, Is.EqualTo(new[]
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
			Assert.That(handoff.MatchPending(twoYards, 1, 1, 3, 10), Is.Empty, "one lease near two new yards is ambiguous");
			Assert.That(handoff.MatchPending(twoYards[..1], 11, 1, 3, 10), Is.Empty, "expired leases cannot bind later");
		}

		[Test]
		public void PendingAndFailedPlacementKeepTheYardFieldClaimUntilItIsActuallyServed()
		{
			var handoff = new ExpansionYardRefineryHandoff();
			handoff.Bind(30, 3);
			handoff.RemoveServedFields(_ => false); // no site yet, or placement failed
			Assert.That(handoff.FieldFor(30), Is.EqualTo(3));
			Assert.That(handoff.ReservedForOtherYard(3, 31), Is.True);

			handoff.RemoveServedFields(_ => false); // a queued placement is still pending
			Assert.That(handoff.FieldFor(30), Is.EqualTo(3));
			handoff.RemoveServedFields(field => field == 3); // the field is now served
			Assert.That(handoff.FieldFor(30), Is.Null);
		}

		[Test]
		public void UnboundProducersKeepTheLegacyClaimPathAndBoundProducersCannotFallThrough()
		{
			var provider = Source("CA/Traits/BotModules/IBotExpansionTargetProvider.cs");
			Assert.That(provider, Does.Contain("CPos? RefineryHandoffField(uint producerId) => null;"));
			Assert.That(provider, Does.Contain("bool RefineryClaimMatchesHandoff(uint producerId, RefineryAnchorClaim claim) => true;"));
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
		}
	}
}
