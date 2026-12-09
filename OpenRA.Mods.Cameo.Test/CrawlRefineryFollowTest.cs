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
	public sealed class CrawlRefineryFollowTest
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
			Assert.That(log, Does.Contain(".Str(\"reason\", \"refinery_reachable\")\n\t\t\t\t.Int(\"field\", field));\n#if CAMEO_DEV_LOGGING\n"), "a slot starts only at a logged crawl_stop");
			Assert.That(log, Does.Contain("StartCrawlRefineryFollow(field, tick);"));

			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\tUpdateCrawlRefineryFollow(scores, refineryCells, refinery);"));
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
