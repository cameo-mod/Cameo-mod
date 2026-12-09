#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software.
 * It is made available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// OBSERVATION-GAP P0 (row scout_region_cooloff): DELTA_02 K3 "served" + region cool-off, DELTA_03 0cb456df N2 (signals) and N3 (no claim/return loop,
	// list cleared with the region caches). The module needs a world, so the rules are tested on ScoutRegionCooloff and the real PickScoutRegion over a grid
	// RegionMemory, and the module wiring is pinned in the source.
	[TestFixture]
	public sealed class ObservationGapCooloffTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Scout() => Source("mods/Cameo/Traits/BotModules/ScoutBotModule.cs");

		static string Cooloff() => Source("mods/Cameo/Traits/BotModules/ScoutBotModule.Cooloff.cs");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		// Two grid regions side by side: 0 (x 0..9) and 1 (x 10..19).
		static RegionMemory TwoRegions() => new(new CPos(0, 0), new CPos(19, 9), 10);

		static int PickOn(RegionMemory regions, IReadOnlySet<int> taken) =>
			ScoutBotModule.PickScoutRegion(regions, new CPos(0, 0), taken, i => 1000, i => 0, i => 0);

		// ---- K3: served ----

		[Test]
		public void AnOldRecordReSeenLiveAfterTheAssignmentServes()
		{
			// K3 (a): first seen at 100, assigned at 500, seen live again at 650.
			Assert.That(ScoutRegionCooloff.Serves(true, 100, 650, 500), Is.True);
		}

		[Test]
		public void ARecordFirstSeenAfterTheAssignmentServes()
		{
			// K3 (b).
			Assert.That(ScoutRegionCooloff.Serves(true, 700, 700, 500), Is.True);
		}

		[Test]
		public void OnlyOldUnrefreshedRecordsDoNotServe()
		{
			// K3 (c): the frozen path never refreshes a record, so an old memory never serves the region before the scout leaves.
			Assert.That(ScoutRegionCooloff.Serves(true, 100, 100, 500), Is.False);
			Assert.That(ScoutRegionCooloff.Serves(true, 100, 500, 500), Is.False, "seen at the assignment tick is not after it");
			Assert.That(ScoutRegionCooloff.Serves(false, 900, 900, 500), Is.False, "only a building serves");
		}

		// ---- K3 (c): cool-off after an unserved retarget ----

		[Test]
		public void AnUnservedRegionIsNotRePickedWithinItsCooloff()
		{
			var regions = TwoRegions();
			var cooloff = new ScoutRegionCooloff();
			var taken = new HashSet<int>();
			var scratch = new HashSet<int>();

			// Region 0 is the pick (equal scores; the lower index wins the tie).
			Assert.That(PickOn(regions, taken), Is.EqualTo(0));

			// Assigned at 100, retargeted unserved at 850 (RetargetTicks 750): it cools for 3000.
			cooloff.Start(0, 850, 3000);
			Assert.That(cooloff.IsCooling(0, 851), Is.True);
			Assert.That(ScoutRegionCooloff.Pick(t => PickOn(regions, t), taken, cooloff, 900, i => true, scratch), Is.EqualTo(1));
			Assert.That(ScoutRegionCooloff.Pick(t => PickOn(regions, t), taken, cooloff, 3849, i => true, scratch), Is.EqualTo(1));

			// The cool-off ended: region 0 is the pick again.
			Assert.That(cooloff.IsCooling(0, 3850), Is.False);
			Assert.That(ScoutRegionCooloff.Pick(t => PickOn(regions, t), taken, cooloff, 3850, i => true, scratch), Is.EqualTo(0));
		}

		[Test]
		public void AnEmptyListIsTheOriginalPick()
		{
			var regions = TwoRegions();
			var taken = new HashSet<int> { 0 };
			Assert.That(ScoutRegionCooloff.Pick(t => PickOn(regions, t), taken, new ScoutRegionCooloff(), 100, i => true, new HashSet<int>()),
				Is.EqualTo(PickOn(regions, taken)));
		}

		[Test]
		public void AServedRegionLeavesTheList()
		{
			var cooloff = new ScoutRegionCooloff();
			cooloff.Start(4, 100, 3000);
			Assert.That(cooloff.Forget(4), Is.True);
			Assert.That(cooloff.IsCooling(4, 200), Is.False);
			Assert.That(cooloff.Count, Is.EqualTo(0));
		}

		// ---- N3: no claim/return loop ----

		[Test]
		public void WhenEveryStaleRegionCoolsTheSoonestEndingOneIsAssigned()
		{
			// N3 (a): both stale regions cool; the pick returns the one whose cool-off ends first, never -1.
			var regions = TwoRegions();
			var cooloff = new ScoutRegionCooloff();
			cooloff.Start(0, 100, 3000);
			cooloff.Start(1, 50, 3000);
			var taken = new HashSet<int>();

			var region = ScoutRegionCooloff.Pick(t => PickOn(regions, t), taken, cooloff, 200, i => true, new HashSet<int>());
			Assert.That(region, Is.EqualTo(1), "region 1 ends at 3050, region 0 at 3100");

			// With a stale region left, the scan does not release the scout to the pool, and the assignment above keeps it on an order.
			var scout = new UnitWposWrapper(TestFixtures.Uninitialized.Actor());
			var scouts = new List<UnitWposWrapper> { scout };
			var targets = new Dictionary<Actor, (int Region, int AssignedTick)>();
			var pool = new List<UnitWposWrapper>();
			Assert.That(ScoutBotModule.ReleaseScoutsIfNoStaleRegions(true, scouts, targets, pool), Is.False);
			Assert.That(pool, Is.Empty, "no return to the pool that scan");
			Assert.That(scouts, Has.Count.EqualTo(1));
		}

		[Test]
		public void TheSoonestCoolingRegionSkipsTakenAndFreshRegions()
		{
			var cooloff = new ScoutRegionCooloff();
			cooloff.Start(0, 100, 3000); // ends 3100
			cooloff.Start(1, 50, 3000);  // ends 3050, taken by another scout
			cooloff.Start(2, 0, 3000);   // ends 3000, not stale any more
			cooloff.Start(3, 0, 100);    // ended at 100

			var region = cooloff.SoonestCooling(200, new HashSet<int> { 1 }, i => i != 2);
			Assert.That(region, Is.EqualTo(0));
			Assert.That(cooloff.SoonestCooling(200, new HashSet<int> { 0, 1 }, i => i != 2), Is.EqualTo(-1));
		}

		[Test]
		public void TheExclusionSetHoldsTakenAndOnlyRunningCooloffs()
		{
			var cooloff = new ScoutRegionCooloff();
			cooloff.Start(3, 0, 100);
			cooloff.Start(4, 0, 3000);
			var into = new HashSet<int> { 99 };

			cooloff.FillExcluded(into, new HashSet<int> { 7 }, 500);

			Assert.That(into, Is.EquivalentTo(new[] { 7, 4 }));
		}

		[Test]
		public void ARegionSpaceChangeClearsTheList()
		{
			// N3 (b): the list is keyed by region index and dropped with the other region caches.
			var cooloff = new ScoutRegionCooloff();
			cooloff.Start(1, 0, 3000);
			cooloff.Clear();
			Assert.That(cooloff.Count, Is.EqualTo(0));

			var scout = Scout();
			var drop = scout.Substring(scout.IndexOf("void DropRegionCaches()", StringComparison.Ordinal));
			drop = drop.Substring(0, drop.IndexOf("\n\t\t}\n", StringComparison.Ordinal));
			Assert.That(drop, Does.Contain("regionCooloff.Clear();"));
		}

		// ---- N2: outcome signals ----

		[Test]
		public void DownIsAServingBuildingFirstSeenInsideTheCooloff()
		{
			var window = new ScoutRegionCooloff.Window(1000, 4000);
			Assert.That(ScoutRegionCooloff.DownSignal(window, 1000), Is.True);
			Assert.That(ScoutRegionCooloff.DownSignal(window, 3999), Is.True);
			Assert.That(ScoutRegionCooloff.DownSignal(window, 999), Is.False);
			Assert.That(ScoutRegionCooloff.DownSignal(window, 4000), Is.False);
		}

		[Test]
		public void UpIsAReassignmentWithin750TicksAfterTheCooloffEnded()
		{
			var window = new ScoutRegionCooloff.Window(1000, 4000);
			Assert.That(ScoutRegionCooloff.UpSignal(window, 4000), Is.True);
			Assert.That(ScoutRegionCooloff.UpSignal(window, 4750), Is.True);
			Assert.That(ScoutRegionCooloff.UpSignal(window, 4751), Is.False);
			Assert.That(ScoutRegionCooloff.UpSignal(window, 3999), Is.False, "assigned while still cooling (the N3 fallback) is no up signal");
		}

		// ---- the knob ----

		[Test]
		public void TheKnobStaysAtItsPriorWithoutAProviderAndIsClamped()
		{
			Assert.That(ScoutRegionCooloff.Knob, Is.EqualTo("scout.region_cooloff_ticks"));
			Assert.That(RefineryLearn.Resolve(null, ScoutRegionCooloff.Knob, ScoutRegionCooloff.ClampTicks(3000), ScoutRegionCooloff.MinTicks, ScoutRegionCooloff.MaxTicks),
				Is.EqualTo(3000));
			Assert.That(ScoutRegionCooloff.ClampTicks(100), Is.EqualTo(750));
			Assert.That(ScoutRegionCooloff.ClampTicks(20000), Is.EqualTo(9000));
		}

		[Test]
		public void TheKnobIsRegisteredWithItsBoundsAndPrior()
		{
			var registry = Source("packaging/learnables.yaml");
			var at = registry.IndexOf("\n    scout.region_cooloff_ticks:\n", StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThanOrEqualTo(0), "the registry row exists");
			var row = registry.Substring(at);
			var following = Regex.Match(row.Substring(1), @"\n    [A-Za-z0-9_.]+:\n");
			if (following.Success)
				row = row.Substring(0, following.Index + 1);

			Assert.That(row, Does.Contain("knob: RegionCooloffTicks"));
			Assert.That(row, Does.Contain("bounds: min=750,max=9000,safety_floor=750,unit=ticks"));
			Assert.That(row, Does.Contain("\n        prior: 3000\n"));
			Assert.That(row, Does.Contain("method: learn_all_v1_four_value_geometric_mean"));
			Assert.That(row, Does.Contain("state: wired_inert_without_provider"));
		}

		// ---- wiring ----

		[Test]
		public void TheRowIsOffInCodeRegisteredAndHasItsSwitchGroup()
		{
			var scout = Scout();
			Assert.That(scout, Does.Contain("public readonly bool RegionCooloffEnabled = false;"));
			Assert.That(scout, Does.Contain("public readonly int RegionCooloffTicks = 3000;"));
			Assert.That(Cooloff(), Does.Contain("bool RegionCooloffOn => Info.RegionCooloffEnabled && !ablateRegionCooloff.Off(player, AblationIds.ScoutRegionCooloff);"));
			Assert.That(OpenRA.Mods.Cameo.Dev.AblationSpec.RegistryIds(), Does.Contain("scout_region_cooloff"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  scout_region_cooloff: neutral"));
			Assert.That(switches, Does.Contain("\n  scout_region_cooloff:              #"));
			Assert.That(switches, Does.Contain("      RegionCooloffEnabled: true"));
		}

		[Test]
		public void RowOffIsTheOriginalPickAndTheOriginalRetargetWait()
		{
			var scout = Scout();
			Assert.That(scout, Does.Contain("if (!RegionCooloffOn)\n\t\t\t\treturn ChooseScoutTargetCore(regions, scout, tick, taken);"));
			Assert.That(scout, Does.Contain("if (hasTarget && cooloffOn)\n\t\t\t\t\tserved = RegionServed(regions, target.Region, target.AssignedTick, out downFirstSeen);"));
			Assert.That(scout, Does.Contain("if (hasTarget && !served && !actor.IsIdle)"), "row off: served stays false, the wait is the original one");
		}

		[Test]
		public void ServedReadsOnlyTheFogMemory()
		{
			var cooloff = Cooloff();
			var served = cooloff.Substring(cooloff.IndexOf("bool RegionServed(", StringComparison.Ordinal));
			served = served.Substring(0, served.IndexOf("\n\t\t}\n", StringComparison.Ordinal));
			Assert.That(served, Does.Contain("situation.Remembered(enemy)"));
			foreach (var banned in new[] { "World.Actors", "world.Actors", "ActorsHavingTrait", "CanBeViewedByPlayer", "ActorMap", "Trait<" })
				Assert.That(served, Does.Not.Contain(banned), banned);
		}
	}
}
