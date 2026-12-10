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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;
using Kind = OpenRA.Mods.Cameo.Traits.BotModules.ExpansionSiteLadder.ProductionKind;
using Ladder = OpenRA.Mods.Cameo.Traits.BotModules.ExpansionSiteLadder;
using Rung = OpenRA.Mods.Cameo.Traits.BotModules.ExpansionSiteLadder.Rung;

namespace OpenRA.Mods.Cameo.Test
{
	// EXP-FOLLOWUP-01 (d1) (M7 site ladder, row exp_site_ladder; design 01 + addendum 02, Fable F3/F4/F8/F9): the per-yard site counts, the rung derived from
	// them, the changed-only exp_site_state rule, the loss causes, and the switch (default off in code, ablation id exp_site_ladder). No behaviour in d1.
	[TestFixture]
	public sealed class ExpSiteLadder01Test
	{
		const string SourceRoot = "source/mods/";

		static string Source(string path) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, SourceRoot, path)).Replace("\r\n", "\n");

		const Kind BarracksAndVehicles = Kind.Barracks | Kind.Vehicles;

		// A site with everything: refinery, defence value at the floor, every required kind, depot and radar.
		static Ladder.Counts Full => new(true, Ladder.DefenceFloorValue, 2, BarracksAndVehicles, BarracksAndVehicles, true, true);

		[Test]
		public void EachRungIsDerivedFromTheCountsInStrictOrder()
		{
			Assert.That(Ladder.Derive(Full), Is.EqualTo(Rung.Done));
			Assert.That(Ladder.Derive(Full with { Radar = false }), Is.EqualTo(Rung.P4), "radar missing");
			Assert.That(Ladder.Derive(Full with { Depot = false }), Is.EqualTo(Rung.P4), "depot missing");
			Assert.That(Ladder.Derive(Full with { ProductionHave = Kind.Barracks }), Is.EqualTo(Rung.P3), "the vehicle factory is missing");
			Assert.That(Ladder.Derive(Full with { ProductionHave = Kind.None, Depot = false }), Is.EqualTo(Rung.P3), "P3 before P4");
			Assert.That(Ladder.Derive(Full with { DefenceValue = 0, Defences = 0, ProductionHave = Kind.None }), Is.EqualTo(Rung.P2), "P2 before P3");
			Assert.That(Ladder.Derive(Full with { Refinery = false }), Is.EqualTo(Rung.P1), "no refinery = P1 whatever else stands");
			Assert.That(Ladder.Derive(new Ladder.Counts()), Is.EqualTo(Rung.P1), "an empty site");

			Assert.That(new[] { Rung.P1, Rung.P2, Rung.P3, Rung.P4, Rung.Done }.Select(Ladder.Label), Is.EqualTo(new[] { "P1", "P2", "P3", "P4", "Done" }));
		}

		[Test]
		public void TheP2FloorIs600AndInclusive()
		{
			Assert.That(Ladder.DefenceFloorValue, Is.EqualTo(600), "the R1 floor (FrontCoverMinValue); d2 swaps in the full R1 target");
			Assert.That(Ladder.Derive(Full with { DefenceValue = 599 }), Is.EqualTo(Rung.P2), "one below the floor");
			Assert.That(Ladder.Derive(Full with { DefenceValue = 600 }), Is.EqualTo(Rung.Done), "at the floor the defences are met");
			Assert.That(Ladder.Derive(Full with { DefenceValue = 600, Defences = 0 }), Is.EqualTo(Rung.Done), "the value decides, not the number of defences");
			Assert.That(Ladder.Derive(Full with { DefenceValue = 999 }, 1000), Is.EqualTo(Rung.P2), "the floor is a parameter for d2");
		}

		[Test]
		public void ProductionMissingIsTheRequiredKindsNotAtTheSite()
		{
			var c = Full with { ProductionHave = Kind.Barracks | Kind.Naval, ProductionRequired = Kind.Barracks | Kind.Vehicles | Kind.Other };
			Assert.That(c.ProductionMissing, Is.EqualTo(Kind.Vehicles | Kind.Other));
			Assert.That(Ladder.Kinds(c.ProductionMissing), Is.EqualTo("vehicles+other"));
			Assert.That(Ladder.Kinds(c.ProductionHave), Is.EqualTo("barracks+naval"));
			Assert.That(Ladder.Kinds(Kind.None), Is.EqualTo("none"));
			Assert.That((Full with { ProductionRequired = Kind.None, ProductionHave = Kind.None }).ProductionMissing, Is.EqualTo(Kind.None),
				"a faction with no production kind owned anywhere is not held at P3");

			// d1: what the player owns anywhere is required, naval left out (R2: naval only where water placement is legal, d3).
			Assert.That(Ladder.Required(Kind.Barracks | Kind.Vehicles | Kind.Other | Kind.Naval), Is.EqualTo(Kind.Barracks | Kind.Vehicles | Kind.Other));
			Assert.That(Ladder.Required(Kind.Naval), Is.EqualTo(Kind.None));

			var tally = new Ladder.Tally { Refinery = true, DefenceValue = 700, Defences = 1, Production = Kind.Barracks, Depot = true };
			var counts = tally.ToCounts(BarracksAndVehicles);
			Assert.That(counts, Is.EqualTo(new Ladder.Counts(true, 700, 1, Kind.Barracks, BarracksAndVehicles, true, false)));
			Assert.That(Ladder.Derive(counts), Is.EqualTo(Rung.P3));
		}

		[Test]
		public void ABuildingIsClassifiedByTheBaseBuilderLists()
		{
			var barracks = new HashSet<string> { "barr", "hatchery" };
			var vehicles = new HashSet<string> { "weap", "hatchery" };
			var production = new HashSet<string> { "barr", "weap", "hatchery", "airfield", "pool" };
			var naval = new HashSet<string> { "syrd" };

			Assert.That(Ladder.Kind("barr", barracks, vehicles, production, naval), Is.EqualTo(Kind.Barracks));
			Assert.That(Ladder.Kind("hatchery", barracks, vehicles, production, naval), Is.EqualTo(Kind.Barracks | Kind.Vehicles), "one building, two kinds");
			Assert.That(Ladder.Kind("airfield", barracks, vehicles, production, naval), Is.EqualTo(Kind.Other));
			Assert.That(Ladder.Kind("syrd", barracks, vehicles, production, naval), Is.EqualTo(Kind.Naval), "naval even when not in ProductionTypes");
			Assert.That(Ladder.Kind("powr", barracks, vehicles, production, naval), Is.EqualTo(Kind.None));
			Assert.That(Ladder.Kind("barr", null, null, null, null), Is.EqualTo(Kind.None), "no base builder = no production kind");
			Assert.That(Ladder.Kind(null, barracks, vehicles, production, naval), Is.EqualTo(Kind.None));
		}

		[Test]
		public void ARowIsWrittenOnlyWhenTheRungOrACountChanges()
		{
			var c = Full;
			Assert.That(Ladder.RowDue(null, default, Ladder.Derive(c), c), Is.True, "nothing logged yet for this yard");
			Assert.That(Ladder.RowDue("Done", c, Rung.Done, c), Is.False, "the same counts on the next replan write nothing");

			var hit = c with { DefenceValue = 900 };
			Assert.That(Ladder.Derive(hit), Is.EqualTo(Rung.Done));
			Assert.That(Ladder.RowDue("Done", c, Ladder.Derive(hit), hit), Is.True, "a count changed, the rung did not");

			var lost = c with { Radar = false };
			Assert.That(Ladder.RowDue("Done", c, Ladder.Derive(lost), lost), Is.True, "the rung changed (Done -> P4)");
			Assert.That(Ladder.RowDue("P4", lost, Ladder.Derive(lost), lost), Is.False);
		}

		[Test]
		public void ABuildingCountsAtTheNearestLadderYardInsideTheRadiusOnly()
		{
			var centres = new[] { new CPos(10, 10), new CPos(30, 10) };
			Assert.That(Ladder.NearestWithin(new CPos(12, 10), centres, 12), Is.EqualTo(0));
			Assert.That(Ladder.NearestWithin(new CPos(25, 10), centres, 12), Is.EqualTo(1), "nearer the second yard");
			Assert.That(Ladder.NearestWithin(new CPos(20, 10), centres, 12), Is.EqualTo(0), "a tie goes to the lower yard id (one count, never two)");
			Assert.That(Ladder.NearestWithin(new CPos(42, 10), centres, 12), Is.EqualTo(1), "12 cells away: inside (inclusive)");
			Assert.That(Ladder.NearestWithin(new CPos(43, 10), centres, 12), Is.EqualTo(-1), "13 cells away: outside");
			Assert.That(Ladder.NearestWithin(new CPos(10, 10), Array.Empty<CPos>(), 12), Is.EqualTo(-1));
			Assert.That(Ladder.NearestWithin(new CPos(10, 10), null, 12), Is.EqualTo(-1));
			Assert.That(Ladder.DefaultSiteRadiusCells, Is.EqualTo(new BaseBuilderBotModuleCAInfo().ExpansionSafetyScanCells), "the P1 site radius");
		}

		[Test]
		public void ALossIsKilledRemovedOrCapturedAndAPackUpIsNoLoss()
		{
			// At the world's removal of the yard (exact tick): the engine kill, a sale or an unmatched transform (disposed alive), an owner change (not disposed).
			Assert.That(Ladder.LossCause(true, true, true, true), Is.EqualTo(Ladder.CauseKilled));
			Assert.That(Ladder.LossCause(true, false, true, true), Is.EqualTo(Ladder.CauseRemoved));
			Assert.That(Ladder.LossCause(true, false, false, true), Is.EqualTo(Ladder.CauseCaptured));

			// At the prune fallback: the actor may be gone already.
			Assert.That(Ladder.LossCause(false, false, false, false), Is.EqualTo(Ladder.CauseGone));
			Assert.That(Ladder.LossCause(true, false, false, false), Is.EqualTo(Ladder.CauseGone), "same owner, alive, out of the world");

			// The pack-up is the engine transform pairing, the same fact as the deploy pairing, run the other way (yard -> MCV).
			var yardCell = new CPos(20, 20);
			var offset = new CVec(1, 1);
			Assert.That(ExpansionRefineryTxn.TransformMatches(true, true, true, "mcv", "mcv", yardCell, offset, yardCell + offset), Is.True);
			Assert.That(ExpansionRefineryTxn.TransformMatches(true, false, true, "mcv", "mcv", yardCell, offset, yardCell + offset), Is.False,
				"a yard not marked for disposal did not pack up");
			Assert.That(ExpansionRefineryTxn.TransformMatches(true, true, true, "mcv", "mcv", yardCell, offset, yardCell), Is.False, "another MCV nearby");
		}

		[Test]
		public void PruneReturnsTheRecordsItDropsWithTheirLadderState()
		{
			var txn = new ExpansionRefineryTxn();
			var kept = txn.Open(1, 10, new CPos(5, 5), new CPos(9, 9), false, 100);
			var dropped = txn.Open(2, 11, new CPos(50, 5), new CPos(55, 9), false, 100);
			Assert.That(kept.DeathTick, Is.EqualTo(-1));
			Assert.That(kept.PackedTick, Is.EqualTo(-1));
			Assert.That(kept.SiteRung, Is.Null, "nothing logged yet");

			dropped.SiteRung = "P2";
			Assert.That(txn.Prune(new HashSet<uint> { 1, 2 }), Is.Null, "nothing dropped");
			var removed = txn.Prune(new HashSet<uint> { 1 });
			Assert.That(removed, Is.EqualTo(new[] { dropped }));
			Assert.That(removed[0].SiteRung, Is.EqualTo("P2"), "the last logged rung goes with the lost row");
			Assert.That(txn.Records, Is.EqualTo(new[] { kept }));
			Assert.That(txn.Prune(null), Is.Null, "no census, no drop");
		}

		[Test]
		public void TheSwitchIsOffInCodeAndRegistered()
		{
			Assert.That(AblationIds.ExpSiteLadder, Is.EqualTo("exp_site_ladder"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain(AblationIds.ExpSiteLadder));
			Assert.That(new BaseBuilderBotModuleCAInfo().ExpSiteLadderEnabled, Is.False);
			var planner = (ExpansionPlannerBotModuleInfo)Activator.CreateInstance(typeof(ExpansionPlannerBotModuleInfo), true);
			Assert.That(planner.ExpSiteLadder, Is.False);
		}

		// The one source pin (not testable without a world): the counts ride on the replan's existing own-actor walk, the ladder adds no actor walk or circle query.
		[Test]
		public void TheCountsRideOnTheReplanCensus()
		{
			var planner = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			var begin = planner.IndexOf("var siteLadder = SiteLadderBegin();", StringComparison.Ordinal);
			Assert.That(begin, Is.GreaterThanOrEqualTo(0));
			var walk = planner.IndexOf("foreach (var a in world.Actors)", begin, StringComparison.Ordinal);
			var tally = planner.IndexOf("SiteLadderTally(siteLadder, a);", StringComparison.Ordinal);
			var census = planner.IndexOf("RefineryTxnCensus(yardObservations, liveYardIds);\n\t\t\t\tSiteLadderSettle(siteLadder);", StringComparison.Ordinal);
			Assert.That(walk, Is.GreaterThan(begin));
			Assert.That(tally, Is.GreaterThan(walk));
			Assert.That(census, Is.GreaterThan(tally), "settled after the prune of RefineryTxnCensus");

			var ladder = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.SiteLadder.cs");
			Assert.That(ladder, Does.Not.Contain("world.Actors"));
			Assert.That(ladder, Does.Not.Contain("FindActorsInCircle"));
			Assert.That(ladder, Does.Contain("t.DefenceValue += SiteDefenceValue.Friendly(info, a);"), "K2: the defence value through the one accessor");
		}
	}
}
