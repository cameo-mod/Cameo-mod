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
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Follow = OpenRA.Mods.Cameo.Traits.BotModules.CrawlRefineryFollow;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL-FIX-E C1 / X5 crawl_refinery_follow (PLAYTEST_20261209E_CRAWL_FIX_DESIGN_01/_02, Fable K3). Log only: after crawl_stop refinery_reachable each field has its own slot until its
	// refinery stands (placed) or the field leaves the plan (abandoned); the row names the first blocker. The slot map is pure, so the state machine is pinned here without a World.
	[TestFixture]
	public sealed class CrawlRefineryFollowTest02
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static Follow.Observation Waiting(bool wanted = true, bool noCash = false, bool valueCap = false, string busy = null, string stage = null) =>
			new(true, false, false, false, false, noCash, valueCap, busy, stage, wanted);

		static Follow.Observation Placed() => new(true, false, true, false, false, false, false, null, null, true);

		static Follow.Observation Gone() => new(false, false, false, false, false, false, false, null, null, true);

		[Test]
		public void ASetSlotEndsPlacedAndClears()
		{
			var slots = new Dictionary<int, Follow.Slot>();
			Follow.Start(slots, 7, new CPos(40, 40), 1000);
			var slot = slots[7];

			Assert.That(Follow.Advance(slots, slot, Waiting(), 1250, out var state, out var blocker), Is.True, "the first replan writes the first blocker");
			Assert.That(state, Is.EqualTo("not_started"));
			Assert.That(blocker, Is.EqualTo("none"));
			Assert.That(Follow.Advance(slots, slot, Waiting(), 1500, out _, out _), Is.False, "the same blocker is not written again before 1500 ticks");
			Assert.That(Follow.Advance(slots, slot, Waiting(), 2750, out _, out _), Is.True, "but after 1500");

			Assert.That(Follow.Advance(slots, slot, Placed(), 3000, out state, out _), Is.True, "the end is written");
			Assert.That(state, Is.EqualTo("placed"));
			Assert.That(slots.ContainsKey(7), Is.False, "and the slot clears");
		}

		[Test]
		public void ASetSlotEndsAbandonedWhenTheFieldLeavesThePlanOrIsParked()
		{
			var slots = new Dictionary<int, Follow.Slot>();
			Follow.Start(slots, 3, new CPos(10, 10), 0);
			Assert.That(Follow.Advance(slots, slots[3], Gone(), 250, out var state, out _), Is.True);
			Assert.That(state, Is.EqualTo("abandoned"));
			Assert.That(slots, Is.Empty);

			Follow.Start(slots, 4, new CPos(10, 10), 0);
			var parked = new Follow.Observation(true, true, false, false, false, false, false, null, null, true);
			Follow.Advance(slots, slots[4], parked, 250, out state, out _);
			Assert.That(state, Is.EqualTo("abandoned"));
			Assert.That(slots, Is.Empty);
		}

		[Test]
		public void NoRowWhileNoSlotIsSet()
		{
			var source = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlRefineryFollow.cs");
			Assert.That(source, Does.Contain("if (crawlRefineryFollow.Count == 0)\n\t\t\t\treturn;"), "nothing is read or written while no field is followed");
			Assert.That(source.IndexOf("#if CAMEO_DEV_LOGGING", StringComparison.Ordinal), Is.LessThan(source.IndexOf("public partial class ExpansionPlannerBotModule", StringComparison.Ordinal)), "DEV only");

			var log = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.DecisionLog.cs");
			// G-REF-2 F1: the crawl_stop row may carry a detail field, so the line is built first and committed once, right before the DEV block.
			Assert.That(log, Does.Contain(".Str(\"reason\", \"refinery_reachable\")\n\t\t\t\t.Int(\"field\", field);\n\t\t\tif (detail != null)\n\t\t\t\tline = line.Str(\"detail\", detail);\n\n\t\t\tdecisionHub.Decisions.Commit(line);\n#if CAMEO_DEV_LOGGING\n"), "a slot starts only at a logged crawl_stop");
			Assert.That(log, Does.Contain("StartCrawlRefineryFollow(field, tick);"));

			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\tObserveCrawlPublication();\n\t\t\tUpdateCrawlRefineryFollow(scores, refineryCells, refinery); // CRAWL-FIX-E X5, log only\n#endif"));
		}

		// K3: two stops on different fields keep two slots; a second stop on the same field restarts it.
		[Test]
		public void EachFieldHasItsOwnSlotAndASecondStopRestartsIt()
		{
			var slots = new Dictionary<int, Follow.Slot>();
			Follow.Start(slots, 1, new CPos(10, 10), 100);
			Follow.Start(slots, 2, new CPos(50, 50), 200);
			Assert.That(slots.Count, Is.EqualTo(2), "two stops inside 3000 ticks no longer overwrite each other");

			Follow.Start(slots, 1, new CPos(10, 10), 900);
			Assert.That(slots.Count, Is.EqualTo(2));
			Assert.That(slots[1].Since, Is.EqualTo(900), "the same field restarts its slot");
			Assert.That(slots[2].Since, Is.EqualTo(200));
		}

		[Test]
		public void TheFirstTrueBlockerWinsInTheDesignOrder()
		{
			Assert.That(Follow.BlockerOf(Waiting(wanted: false, noCash: true, valueCap: true, busy: "nuke", stage: "S1Power")), Is.EqualTo("no_cash"));
			Assert.That(Follow.BlockerOf(Waiting(wanted: false, valueCap: true, busy: "nuke", stage: "S1Power")), Is.EqualTo("value_cap"));
			Assert.That(Follow.BlockerOf(Waiting(wanted: false, busy: "nuke", stage: "S1Power")), Is.EqualTo("queue_busy"));
			Assert.That(Follow.BlockerOf(Waiting(wanted: false, stage: "S1Power")), Is.EqualTo("stage"));
			Assert.That(Follow.BlockerOf(Waiting(wanted: false)), Is.EqualTo("not_wanted"));
			Assert.That(Follow.BlockerOf(Waiting()), Is.EqualTo("none"));

			var busy = Waiting(busy: "nuke");
			Assert.That(Follow.DetailOf(busy, "queue_busy"), Is.EqualTo("nuke"), "the item that holds the lanes");
			var stage = Waiting(stage: "S3Opening");
			Assert.That(Follow.DetailOf(stage, "stage"), Is.EqualTo("S3Opening"), "the stage that won");
		}

		[Test]
		public void ABlockerChangeIsWrittenAtOnce()
		{
			var slots = new Dictionary<int, Follow.Slot>();
			Follow.Start(slots, 5, new CPos(0, 0), 0);
			var slot = slots[5];
			Assert.That(Follow.Advance(slots, slot, Waiting(noCash: true), 250, out _, out var b1), Is.True);
			Assert.That(b1, Is.EqualTo("no_cash"));
			Assert.That(Follow.Advance(slots, slot, Waiting(busy: "silo"), 500, out _, out var b2), Is.True);
			Assert.That(b2, Is.EqualTo("queue_busy"));

			var queued = new Follow.Observation(true, false, false, true, false, false, false, null, null, true);
			var producing = new Follow.Observation(true, false, false, true, true, false, false, null, null, true);
			Assert.That(Follow.StateOf(queued), Is.EqualTo("queued"));
			Assert.That(Follow.StateOf(producing), Is.EqualTo("producing"));
		}

		// ---- G_REF_2_PARK_ORPHAN_RCA_01 C2 + F2 (Fable PASS 88936e03) ----

		[Test]
		public void TheOldObservationHasNoWaitEndAndNoClaimBlocker()
		{
			var o = Waiting();
			Assert.That(o.WaitOver, Is.False);
			Assert.That(o.ClaimDetail, Is.Null);
			Assert.That(Follow.BlockerOf(o), Is.EqualTo("none"));
		}

		[Test]
		public void AnEndedWaitParkClosesTheFollowAsExpiredButAPlacedRefineryWins()
		{
			var expired = new Follow.Observation(true, false, false, true, true, false, true, null, null, true, true, null);
			Assert.That(Follow.StateOf(expired), Is.EqualTo("expired"), "the wait park ran out: even a refinery in production does not count");
			Assert.That(Follow.Ends("expired"), Is.True);

			var placed = new Follow.Observation(true, false, true, false, false, false, false, null, null, true, true, null);
			Assert.That(Follow.StateOf(placed), Is.EqualTo("placed"));
			var gone = new Follow.Observation(false, false, false, false, false, false, false, null, null, true, true, null);
			Assert.That(Follow.StateOf(gone), Is.EqualTo("abandoned"));

			var slots = new Dictionary<int, Follow.Slot>();
			Follow.Start(slots, 4, new CPos(10, 10), 0);
			Assert.That(Follow.Advance(slots, slots[4], expired, 3000, out var state, out var blocker), Is.True, "the end is always written");
			Assert.That(state, Is.EqualTo("expired"));
			Assert.That(blocker, Is.EqualTo("value_cap"), "the blocker at the end is what held the refinery");
			Assert.That(slots, Does.Not.ContainKey(4));
		}

		[Test]
		public void TheClaimDetailIsServedThenBlockedThenNoDemand()
		{
			Assert.That(Follow.ClaimServed, Is.EqualTo("served"));
			Assert.That(Follow.ClaimBlocked, Is.EqualTo("blocked"));
			Assert.That(Follow.ClaimNoDemand, Is.EqualTo("no_demand"));

			Assert.That(Follow.ClaimDetailOf(true, true, true), Is.Null, "an unblocked anchor in the claim order: the claim holds the field");
			Assert.That(Follow.ClaimDetailOf(false, true, true), Is.EqualTo("served"));
			Assert.That(Follow.ClaimDetailOf(false, false, true), Is.EqualTo("blocked"));
			Assert.That(Follow.ClaimDetailOf(false, false, false), Is.EqualTo("no_demand"));

			var o = new Follow.Observation(true, false, false, false, false, true, true, "nuke", "S1Power", false, false, "served");
			Assert.That(Follow.BlockerOf(o), Is.EqualTo("not_in_claim_order"), "first: the claim does not hold the field, so cash and lanes do not matter yet");
			Assert.That(Follow.DetailOf(o, "not_in_claim_order"), Is.EqualTo("served"));
		}

		[Test]
		public void ARepeatCountsExpiredFollowsOfOneField()
		{
			var repeats = new Dictionary<int, int>();
			Follow.NoteEnd(repeats, 6, "expired");
			Follow.NoteEnd(repeats, 6, "expired");
			Follow.NoteEnd(repeats, 6, "abandoned");
			Assert.That(repeats[6], Is.EqualTo(2), "abandoned keeps the count");

			var slots = new Dictionary<int, Follow.Slot>();
			Follow.Start(slots, 6, new CPos(0, 0), 100, repeats[6]);
			Assert.That(slots[6].Repeat, Is.EqualTo(2));

			Follow.NoteEnd(repeats, 6, "placed");
			Assert.That(repeats, Does.Not.ContainKey(6), "a placed refinery clears it");
			Follow.Start(slots, 7, new CPos(0, 0), 100);
			Assert.That(slots[7].Repeat, Is.EqualTo(0));
		}

		[Test]
		public void ASecondStartOnAFollowedFieldClosesTheOpenSlotAsExpired()
		{
			// Fable K1 (review 70e76841): the orphan loop re-reaches the field in the replan its wait park ended in, before the follow update; the open slot closes first.
			var slots = new Dictionary<int, Follow.Slot>();
			var repeats = new Dictionary<int, int>();
			Assert.That(Follow.CloseForRestart(slots, repeats, 8), Is.Null, "no open slot: nothing to close");
			Follow.Start(slots, 8, new CPos(3, 3), 100, 0);
			Follow.Advance(slots, slots[8], Waiting(valueCap: true), 350, out _, out _);

			var open = Follow.CloseForRestart(slots, repeats, 8);
			Assert.That(open, Is.Not.Null);
			Assert.That(open.LastBlocker, Is.EqualTo("value_cap"), "the closing row carries the last blocker it wrote");
			Assert.That(slots, Does.Not.ContainKey(8));
			Assert.That(repeats[8], Is.EqualTo(1));

			Follow.Start(slots, 8, new CPos(3, 3), 3100, repeats[8]);
			Assert.That(slots[8].Repeat, Is.EqualTo(1), "the new slot has Repeat + 1");

			var follow = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlRefineryFollow.cs");
			var start = follow.IndexOf("void StartCrawlRefineryFollow(int field, int tick)", StringComparison.Ordinal);
			var close = follow.IndexOf("var open = CrawlRefineryFollow.CloseForRestart(crawlRefineryFollow, crawlRefineryFollowRepeats, field);", StringComparison.Ordinal);
			var end = follow.IndexOf("decisionHub.Decisions.Commit(CrawlRefineryFollow.EndLine(Seat, tick, ModuleId, open, \"\", \"expired\", open.LastBlocker ?? \"none\", \"\"));", StringComparison.Ordinal);
			var restart = follow.IndexOf("CrawlRefineryFollow.Start(crawlRefineryFollow, field, center.Value, tick, crawlRefineryFollowRepeats.TryGetValue(field, out var repeat) ? repeat : 0);", StringComparison.Ordinal);
			Assert.That(close, Is.GreaterThan(start));
			Assert.That(end, Is.GreaterThan(close), "one end row for the closed slot");
			Assert.That(restart, Is.GreaterThan(end), "the new slot reads the grown count");
		}

		[Test]
		public void TheClosingRowCarriesEndAgeLastBlockerAndRepeat()
		{
			var slot = new Follow.Slot(9, new CPos(1, 2), 400, 2);
			var line = Follow.EndLine(3, 3400, "mcv_expansion", slot, "proc", "expired", "value_cap", "").Build();
			Assert.That(line, Does.Contain("\"decision\":\"crawl_refinery_follow_end\""));
			Assert.That(line, Does.Contain("\"field\":9,\"refinery\":\"proc\",\"age\":3000,\"end\":\"expired\",\"last_blocker\":\"value_cap\",\"detail\":\"\",\"repeat\":2"));
		}

		[Test]
		public void TheFollowWiresTheWaitEndTheClaimDetailAndTheClosingRow()
		{
			var follow = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.CrawlRefineryFollow.cs");
			Assert.That(follow, Does.Contain("var waitOver = !CrawlRefineryWaitParked(slot.Field);"));
			Assert.That(follow, Does.Contain("earlierStage, wantsRefinery, waitOver, FollowClaimDetail(slot.Field, tick));"));
			Assert.That(follow, Does.Contain("if (CrawlRefineryFollow.Ends(state))\n\t\t\t\t{\n\t\t\t\t\tdecisionHub.Decisions.Commit(CrawlRefineryFollow.EndLine("));
			Assert.That(follow, Does.Contain("CrawlRefineryFollow.NoteEnd(crawlRefineryFollowRepeats, slot.Field, state);"));
			Assert.That(follow, Does.Contain("CrawlRefineryFollow.Start(crawlRefineryFollow, field, center.Value, tick, crawlRefineryFollowRepeats.TryGetValue(field, out var repeat) ? repeat : 0);"));
			Assert.That(follow, Does.Contain("if (i < anchors.Count && ResourceFieldIdForAnchor(i) == field && !AnchorBlockedForClaims(i, tick))"), "the claim's own blocked test on the kept order");
			Assert.That(follow, Does.Contain("#if CAMEO_DEV_LOGGING"), "DEV only");
		}

		[Test]
		public void TheRowCarriesFieldRefineryAgeStateAndBlocker()
		{
			var slot = new Follow.Slot(9, new CPos(1, 2), 400);
			var line = Follow.Line(3, 1900, "mcv_expansion", slot, "proc", "queued", "queue_busy", "nuke").Build();
			Assert.That(line, Does.Contain("\"decision\":\"crawl_refinery_follow\""));
			Assert.That(line, Does.Contain("\"field\":9,\"refinery\":\"proc\",\"age\":1500,\"state\":\"queued\",\"blocker\":\"queue_busy\",\"detail\":\"nuke\""));
		}
	}
}
