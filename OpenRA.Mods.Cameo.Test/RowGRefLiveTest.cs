#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// CONSOLIDATE-FINISH row G, G-REF-1 (CONSOLIDATE_FINISH_ROW_G_BRIEF_01_G_REF_1): the refinery law reads the LIVE unclaimed count against the UNBOUND in-flight count, behind
	// the flag RefInFlightUnbound (default off). The planner and queue-manager state cannot run without an engine, so the wiring is pinned on the source text and the pure
	// parts (the count, the marker lapse) are pinned on their own.
	[TestFixture]
	public sealed class RowGRefLiveTest
	{
		static readonly HashSet<string> Refineries = new(StringComparer.Ordinal) { "proc", "proc.td" };

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string BB = "mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs";
		const string QM = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs";
		const string P01 = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs";
		const string EP = "mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs";
		const string IP = "mods/CA/Traits/BotModules/IBotExpansionTargetProvider.cs";

		static IReadOnlyList<(string Item, bool Bound)> Queue(params (string Item, bool Bound)[] entries) => entries;

		static int Unbound(params IReadOnlyList<(string Item, bool Bound)>[] queues) => RefineryInFlightCA.Count(queues, Refineries).Unbound;

		// The law with the flag on: live unclaimed <= unbound.
		static bool AtMax(int liveUnclaimed, int unbound) => liveUnclaimed <= unbound;

		[Test]
		public void DesignPins_OneReservedAndOneFree_AllowsOneMore_TwoUnboundQueued_Refuses()
		{
			// A reserved (its queued refinery is bound), B free: live unclaimed = 1, unbound = 0 -> one more refinery is allowed.
			Assert.That(AtMax(1, Unbound(Queue(("proc", true)))), Is.False, "1 <= 0 is false: not at max, a refinery may start");
			// Two unbound refineries queued against one live anchor: refused.
			Assert.That(AtMax(1, Unbound(Queue(("proc", false)), Queue(("proc", false)))), Is.True, "1 <= 2: at max");
			// Nothing queued and nothing live: at max (no anchor to serve).
			Assert.That(AtMax(0, Unbound(Queue())), Is.True);
		}

		[Test]
		public void ABoundHeadItemIsNotSubtractedTwice()
		{
			// The failure of "live unclaimed with a head-only count": the bound head refinery already left the live count, so it must not count again.
			var bound = Unbound(Queue(("proc", true), ("power", false)));
			Assert.That(bound, Is.EqualTo(0));
			Assert.That(AtMax(1, bound), Is.False);
		}

		[Test]
		public void TheFlagIsOffByDefaultAndTheInterfaceMemberDefaultsToZero()
		{
			var bb = Source(BB);
			Assert.That(bb, Does.Contain("public readonly bool RefInFlightUnbound = false;"));
			Assert.That(Source(IP), Does.Contain("int UnclaimedAnchorsInReachLive => 0;"));
		}

		[Test]
		public void FlagOffLeavesTheLawLinesByteIdentical()
		{
			var bb = Source(BB);
			// The flag-on branch sits BEFORE the two lines; the lines themselves (and the shadow call above them) are as in G-REF-0.
			Assert.That(bb, Does.Contain("\t\t\t\tif (Info.RefInFlightUnbound)\n\t\t\t\t{\n\t\t\t\t\tvar liveVerdict = law.UnclaimedAnchorsInReachLive <= RefineryUnboundInFlight();"));
			Assert.That(bb, Does.Contain("RefOwnerShadowDev(\"law\", candidate, inProduction, law.UnclaimedAnchorsInReach <= inProduction, caller);\n\t\t\t\treturn law.UnclaimedAnchorsInReach <= inProduction;"));
			var flag = bb.IndexOf("var liveVerdict = law.UnclaimedAnchorsInReachLive", StringComparison.Ordinal);
			var lawLine = bb.IndexOf("\t\t\t\treturn law.UnclaimedAnchorsInReach <= inProduction;\n", StringComparison.Ordinal);
			Assert.That(flag, Is.GreaterThan(0));
			Assert.That(lawLine, Is.GreaterThan(flag));
		}

		[Test]
		public void TheThreeCachedReadersStayOnTheCachedCountWithTheFlagOn()
		{
			// D2: "is there a field with room" keeps the cached number.
			var dir = "mods/CA/Traits/BotModules/BotModuleLogic/";
			var r2 = Source(dir + "BaseBuilderQueueManagerCA.Ref2First.cs");
			var rt = Source(dir + "BaseBuilderQueueManagerCA.RefTier.cs");
			Assert.That(r2, Does.Contain("var fieldUnderCap = law != null && law.UnclaimedAnchorsInReach > 0;"));
			Assert.That(rt, Does.Contain("var fieldUnderCap = law != null && law.UnclaimedAnchorsInReach > 0;"));
			Assert.That(rt, Does.Contain("var anchors = baseBuilder.RefineryLawProvider()?.UnclaimedAnchorsInReach ?? 0;"));
			Assert.That(r2, Does.Not.Contain("UnclaimedAnchorsInReachLive"));
			Assert.That(rt, Does.Not.Contain("UnclaimedAnchorsInReachLive"));
		}

		[Test]
		public void ThePlannerKeepsTheClaimOrderInAReusedListAndReadsItLive()
		{
			var ep = Source(EP);
			Assert.That(ep, Does.Contain("readonly List<int> keptClaimOrder = new();"), "one reused list, never a new list per replan");
			Assert.That(ep, Does.Contain("unclaimedAnchorsInReach = 0;\n\t\t\tkeptClaimOrder.Clear();"), "cleared with the reset (also on the early return)");
			Assert.That(ep, Does.Contain("unclaimedAnchorsInReach = order.Count;\n\t\t\tRefDemandObserved(tick);\n\t\t\tkeptClaimOrder.AddRange(order);"));
			Assert.That(ep, Does.Contain("int IBotExpansionTargetProvider.UnclaimedAnchorsInReachLive => LawActive ? UnclaimedLive(world.WorldTick) : 0;"));

			var from = ep.IndexOf("int UnclaimedLive(int tick)", StringComparison.Ordinal);
			Assert.That(from, Is.GreaterThan(0));
			var body = ep.Substring(from, ep.IndexOf("\n\t\t}\n", from, StringComparison.Ordinal) - from);
			Assert.That(body, Does.Contain("if (i < anchors.Count && !AnchorBlockedForClaims(i, tick))"), "a stale index (anchors rebuilt before the next claim update) counts as blocked");
			Assert.That(body, Does.Not.Contain("new "), "allocation-free");
		}

		[Test]
		public void FieldGateRefreshReusesItsFieldSet()
		{
			var ep = Source(EP);
			Assert.That(ep, Does.Contain("readonly HashSet<int> fieldGateFieldsOf = new();"));
			Assert.That(ep, Does.Contain("var fieldsOf = fieldGateFieldsOf;"));
			Assert.That(ep, Does.Not.Contain("var fieldsOf = new HashSet<int>();"));
		}

		[Test]
		public void ThePlannersOwnQueuedCountReadsTheUnboundCountUnderTheFlag()
		{
			var ep = Source(EP);
			Assert.That(ep, Does.Contain("if (builder != null && builder.Info.RefInFlightUnbound)\n\t\t\t{"));
			Assert.That(ep, Does.Contain("queued = builder.RefineryUnboundInFlight();"));
			// Flag off: the head-only recount, unchanged.
			Assert.That(ep, Does.Contain("else if (builder?.BuildingsBeingProduced != null)\n\t\t\t\tforeach (var r in builder.Info.RefineryTypes)\n\t\t\t\t\tif (builder.BuildingsBeingProduced.TryGetValue(r, out var n))\n\t\t\t\t\t\tqueued += n;"));
		}

		[Test]
		public void ThePlacedMarkerIsWrittenAtBothPlaceOrderSitesWithoutAnObserver()
		{
			var qm = Source(QM);
			Assert.That(qm, Does.Contain("baseBuilder.NoteRefineryPlacementOrder(currentBuilding);\n\t\t\t\tNotePendingTerminal(queue, currentBuilding, currentBuilding.Item, BotQueueTransitionKind.Placed,"), "the sweep path");
			Assert.That(qm, Does.Contain("baseBuilder.NoteRefineryPlacementOrder(item);\n\t\t\tNotePendingTerminal(queue, item, item.Item, BotQueueTransitionKind.Placed,"), "the episode path");

			// The DEV row reads the same set, so DEV and release count alike; the observer is no longer a precondition.
			Assert.That(qm, Does.Contain("internal bool PlacementOrderMarkerLiveDev => true;"));
			Assert.That(qm, Does.Contain("internal bool PlacementOrderPendingDev(ProductionQueue queue, ProductionItem item) => baseBuilder.RefPlacementMarkLive(item);"));

			var bb = Source(BB);
			Assert.That(bb, Does.Contain("if (item == null || !Info.RefineryTypes.Contains(item.Item))\n\t\t\t\treturn;"), "only refinery items are marked");
			Assert.That(bb, Does.Contain("world.WorldTick - tick <= BotQueuePendingTerminal.MaxInFlightTicks"), "the marker lapses like the DEV one");
		}

		[Test]
		public void TheSameWorldTickStartsOfTheAllProducersSweepAreCounted()
		{
			// Without this, a sibling producer of the same sweep would start a second refinery for the same anchor (the order has not reached the queue yet).
			Assert.That(Source(QM), Does.Contain("if (AllProducersOn)\n\t\t\t\t\tbaseBuilder.BuildingsBeingProduced[item.Name] ="), "the pinned increment is untouched");
			Assert.That(Source(QM), Does.Contain("if (AllProducersOn)\n\t\t\t\t\tbaseBuilder.NoteRefineryStart(item.Name);"));
			Assert.That(Source(P01), Does.Contain("if (AllProducersOn)\n\t\t\t\tbaseBuilder.NoteRefineryStart(item.Name);"));
			var bb = Source(BB);
			Assert.That(bb, Does.Contain("return refFlightCount.Unbound + (refSweepStartTick == now ? refSweepStarts : 0);"));
			Assert.That(bb, Does.Contain("if (refFlightWalkTick != now)"), "PERF: one queue walk per world tick");
			Assert.That(bb, Does.Contain("if (!refFlightSeen.Add(queue))"), "a queue two managers share is walked once");
		}

		[Test]
		public void TheBoundTestIsPerItemAndAReservedDemandBindsOnlyOneQueuedRefinery()
		{
			var bb = Source(BB);
			Assert.That(bb, Does.Contain("demand.ReservedClaim != null && demand.RefineryProducer == producer && demand.RefineryItem == item && refFlightUsed.Add(demand)"));
			Assert.That(bb, Does.Contain("(RefDemandBinds(queue.Actor, item.Item) || (item.Done && RefPlacementMarkLive(item)))"));
			// Two queued refineries of one demand: the first binds, the second counts unbound.
			Assert.That(Unbound(Queue(("proc", true), ("proc", false))), Is.EqualTo(1));
		}
	}
}
