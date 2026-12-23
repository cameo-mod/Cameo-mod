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

namespace OpenRA.Mods.Cameo.Test
{
	// EXP-REF-TXN-01 (rows exp_ref_txn, exp_yard_defence; USER playtest 12-07): an expansion MCV's yard is bound to its field by the transform (a team claim too),
	// its queue picks a field-matched refinery, a farther same-field site is used when no flush site exists, the 750-tick deadline is reported, and the new yard
	// is a defence objective from its deploy.
	[TestFixture]
	public sealed class ExpRefTxn01Test
	{
		const string SourceRoot = "source/mods/";

		static string Source(string path) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, SourceRoot, path)).Replace("\r\n", "\n");

		static (CPos Center, IReadOnlyCollection<CPos> Cells) Field(CPos center, params CPos[] cells) => (center, new HashSet<CPos>(cells));

		[Test]
		public void TheRowsAreDefaultOffRegisteredAndOnInGeneric()
		{
			Assert.That(AblationIds.ExpRefTxn, Is.EqualTo("exp_ref_txn"));
			Assert.That(AblationIds.ExpYardDefence, Is.EqualTo("exp_yard_defence"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain(AblationIds.ExpRefTxn));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain(AblationIds.ExpYardDefence));

			var planner = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("public readonly bool ExpRefTxn = false;"), "default off in code");
			Assert.That(planner, Does.Contain("public readonly bool ExpYardDefence = false;"), "default off in code");
			Assert.That(planner, Does.Contain("public readonly int ExpRefTxnDeadlineTicks = 750;"), "USER 12-07");

			var txn = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpRefTxn.cs");
			Assert.That(txn, Does.Contain("bool ExpRefTxnOn => Info.ExpRefTxn && Info.FieldCoverage && Info.DriveRefineries && !ablateExpRefTxn.Off(player, AblationIds.ExpRefTxn);"));
			Assert.That(txn, Does.Contain("bool ExpYardDefenceOn => ExpRefTxnOn && Info.ExpYardDefence && ExpansionRefineryDefenceOn"));

			var latch = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.LatchLoad.cs");
			Assert.That(latch, Does.Contain("_ = ablateExpRefTxn.Off(player, AblationIds.ExpRefTxn);"), "the latch is resolved at load, never from the add hook");
			Assert.That(latch, Does.Contain("_ = ablateExpYardDefence.Off(player, AblationIds.ExpYardDefence);"));

			var yaml = Source("../packaging/ai.yaml");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(yaml, "\t\tExpRefTxn: true\n").Count, Is.EqualTo(1), "the genericbot expansion block only");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(yaml, "\t\tExpYardDefence: true\n").Count, Is.EqualTo(1));
			Assert.That(yaml, Does.Contain("\t\tExpRefTxnDeadlineTicks: 750\n"));
		}

		[Test]
		public void TheTransformPairingIsExact()
		{
			var mcv = new CPos(40, 40);
			var offset = new CVec(-1, -1);
			var yard = new CPos(39, 39);
			Assert.That(ExpansionRefineryTxn.TransformMatches(true, true, true, "fact", "fact", mcv, offset, yard), Is.True);
			Assert.That(ExpansionRefineryTxn.TransformMatches(true, true, true, "FACT", "fact", mcv, offset, yard), Is.True, "actor names are case-insensitive");
			Assert.That(ExpansionRefineryTxn.TransformMatches(true, false, true, "fact", "fact", mcv, offset, yard), Is.False, "an MCV not being disposed did not transform");
			Assert.That(ExpansionRefineryTxn.TransformMatches(false, true, true, "fact", "fact", mcv, offset, yard), Is.False);
			Assert.That(ExpansionRefineryTxn.TransformMatches(true, true, false, "fact", "fact", mcv, offset, yard), Is.False, "own actors only");
			Assert.That(ExpansionRefineryTxn.TransformMatches(true, true, true, "afac", "fact", mcv, offset, yard), Is.False);
			Assert.That(ExpansionRefineryTxn.TransformMatches(true, true, true, null, "fact", mcv, offset, yard), Is.False);
			Assert.That(ExpansionRefineryTxn.TransformMatches(true, true, true, "fact", "fact", mcv, offset, new CPos(40, 39)), Is.False, "one cell off is not this MCV's yard");
		}

		[Test]
		public void ATeamSiteResolvesToItsFieldAndAnAmbiguousSiteStaysUnbound()
		{
			var a = Field(new CPos(10, 10), new CPos(9, 10), new CPos(10, 10), new CPos(11, 10));
			var b = Field(new CPos(30, 10), new CPos(29, 10), new CPos(31, 10));
			var fields = new[] { a, b };

			Assert.That(ExpansionRefineryTxn.ResolveField(new CPos(30, 10), fields, 8), Is.EqualTo(1), "the exact centre first (it need not be a cell of the field)");
			Assert.That(ExpansionRefineryTxn.ResolveField(new CPos(9, 10), fields, 8), Is.EqualTo(0), "the only field that contains the site");
			Assert.That(ExpansionRefineryTxn.ResolveField(new CPos(13, 12), fields, 8), Is.EqualTo(0), "a zone anchor beside the field: the nearest field in range");
			Assert.That(ExpansionRefineryTxn.ResolveField(new CPos(20, 10), fields, 8), Is.EqualTo(-1), "no field cell in range: unbound");
			Assert.That(ExpansionRefineryTxn.ResolveField(new CPos(20, 10), fields, 9), Is.EqualTo(-1), "two fields equally near: never guessed");
			Assert.That(ExpansionRefineryTxn.ResolveField(new CPos(19, 10), fields, 9), Is.EqualTo(0));
			Assert.That(ExpansionRefineryTxn.ResolveField(new CPos(10, 10), null, 8), Is.EqualTo(-1));
		}

		[Test]
		public void TheDeadlineIsInclusiveAndAMissIsReportedOnceWithItsBlocker()
		{
			Assert.That(ExpansionRefineryTxn.Missed(1750, 1000, -1, 750), Is.False, "tick 750 after the deploy is still in time");
			Assert.That(ExpansionRefineryTxn.Missed(1751, 1000, -1, 750), Is.True);
			Assert.That(ExpansionRefineryTxn.Missed(9000, 1000, 1750, 750), Is.False, "a placement in time stays in time");
			Assert.That(ExpansionRefineryTxn.Missed(9000, 1000, 1751, 750), Is.True, "a late placement is late");
			Assert.That(ExpansionRefineryTxn.Missed(9000, 1000, -1, 0), Is.False, "no deadline configured");

			var txn = new ExpansionRefineryTxn();
			txn.Open(7, 3, new CPos(39, 39), new CPos(45, 40), true, 1000);
			txn.Open(7, 99, new CPos(1, 1), new CPos(1, 1), false, 5000);
			Assert.That(txn.Get(7).McvId, Is.EqualTo(3u), "the first record of a yard stands");
			Assert.That(txn.Get(7).Blocker, Is.EqualTo(ExpansionRefineryTxn.BlockerNotAsked));

			txn.ResolveField(7, 2);
			txn.NoteBlocker(7, "gate_MaxRefineries", 1200);
			Assert.That(txn.TakeMisses(1750, 750), Is.Empty);
			var misses = txn.TakeMisses(1751, 750);
			Assert.That(misses.Select(m => (m.YardId, m.Blocker, m.Field, m.TeamClaim)), Is.EqualTo(new[] { (7u, "gate_MaxRefineries", 2, true) }));
			Assert.That(txn.TakeMisses(2000, 750), Is.Empty, "reported once");

			// S5 fix round: an order is not a placement. Only the refinery actor at the ordered site is.
			var site = new CPos(44, 41);
			Assert.That(txn.NoteOrdered(7, site, 2100, 4100, true), Is.True);
			Assert.That(txn.NoteOrdered(7, new CPos(1, 1), 2150, 4150, false), Is.False, "one order at a time");
			Assert.That(txn.Get(7).PlacedTick, Is.EqualTo(-1), "ordered, not placed");
			Assert.That(txn.NoteReceipt(new CPos(44, 42), 2200), Is.Null, "an unrelated refinery one cell off is not this yard's");
			Assert.That(txn.NoteReceipt(site, 2200), Is.SameAs(txn.Get(7)));
			Assert.That((txn.Get(7).OrderedTick, txn.Get(7).PlacedTick, txn.Get(7).Farther), Is.EqualTo((2100, 2200, true)));
			Assert.That(txn.NoteReceipt(site, 2300), Is.Null, "one receipt per order");
			Assert.That(txn.NoteOrdered(7, site, 2400, 4400, false), Is.False, "a placed yard takes no further order");
			txn.NoteBlocker(7, "gate_Economy", 2300);
			Assert.That(txn.Get(7).Blocker, Is.EqualTo("gate_MaxRefineries"), "a placed record keeps the gate that held it");
		}

		[Test]
		public void AnOrderIssuedInTimeIsStillAMissWhenTheRefineryComesLateOrNever()
		{
			// S5 section 2: issued at 750 and rejected; actual placement at 751; an unrelated building.
			var site = new CPos(44, 41);
			var rejected = new ExpansionRefineryTxn();
			rejected.Open(1, 10, new CPos(39, 39), new CPos(45, 40), false, 1000);
			Assert.That(rejected.NoteOrdered(1, site, 1750, 3750, false), Is.True, "issued exactly at the deadline");
			Assert.That(rejected.TakeMisses(1750, 750), Is.Empty);
			Assert.That(rejected.TakeMisses(1751, 750).Select(m => m.YardId), Is.EqualTo(new[] { 1u }), "an order that is out does not hide the miss");
			Assert.That(rejected.SettleOrder(1, 3749), Is.EqualTo(ExpansionRefineryTxn.OrderOutcome.Pending));
			Assert.That(rejected.SettleOrder(1, 3750), Is.EqualTo(ExpansionRefineryTxn.OrderOutcome.Lost));
			Assert.That((rejected.Get(1).OrderedTick, rejected.Get(1).PlacedTick, rejected.Get(1).Blocker), Is.EqualTo((-1, -1, ExpansionRefineryTxn.BlockerOrderLost)));

			var late = new ExpansionRefineryTxn();
			late.Open(1, 10, new CPos(39, 39), new CPos(45, 40), false, 1000);
			late.NoteOrdered(1, site, 1700, 3700, false);
			Assert.That(late.NoteReceipt(site, 1751), Is.Not.Null);
			Assert.That(ExpansionRefineryTxn.Missed(1751, 1000, late.Get(1).PlacedTick, 750), Is.True, "the receipt tick is judged, not the order tick");
			Assert.That(late.TakeMisses(1751, 750), Is.Empty, "the late receipt carries the verdict on its own row");

			var inTime = new ExpansionRefineryTxn();
			inTime.Open(1, 10, new CPos(39, 39), new CPos(45, 40), false, 1000);
			inTime.NoteOrdered(1, site, 1700, 3700, false);
			Assert.That(inTime.NoteReceipt(new CPos(45, 41), 1740), Is.Null, "an unrelated building next to the site settles nothing");
			Assert.That(inTime.OrderPending(1), Is.True);
			Assert.That(inTime.NoteReceipt(site, 1750), Is.Not.Null);
			Assert.That(ExpansionRefineryTxn.Missed(9000, 1000, inTime.Get(1).PlacedTick, 750), Is.False);

			var txn = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpRefTxn.cs");
			Assert.That(txn, Does.Contain("if (refineryTxn.Count > 0 && CountsAsFieldRefinery(a.Info) && ExpRefTxnOn)"), "the receipt is the own refinery actor, never a main building");
			Assert.That(txn, Does.Contain("var placed = refineryTxn.NoteReceipt(a.Location, world.WorldTick);"));
			Assert.That(txn, Does.Not.Contain("lastRefineryCells"), "no radius settlement: a refinery near the site proves nothing");
			Assert.That(Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs"), Does.Contain(
				"void IBotExpansionTargetProvider.RefineryHandoffPlacementCommitted(uint producerId) =>\n\t\t\tyardRefineryHandoff.PlacementCommitted(producerId);"),
				"the claim commit places nothing in the transaction");
			var queue = Source("CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(queue, Does.Contain("law.RefineryHandoffPlacementCommitted(handoffId);\n\t\t\t\t\t\t\t\tlaw.RefineryHandoffOrdered(handoffId, placed.Location.Value);"));
		}

		[Test]
		public void AnUnresolvedFieldIsItsOwnBlockerAndAPlacedYardIsNeverAMiss()
		{
			var txn = new ExpansionRefineryTxn();
			txn.Open(1, 10, new CPos(5, 5), new CPos(9, 9), false, 100);
			txn.ResolveField(1, -1);
			Assert.That(txn.Get(1).Blocker, Is.EqualTo(ExpansionRefineryTxn.BlockerUnbound));

			txn.Open(2, 11, new CPos(50, 5), new CPos(55, 9), false, 100);
			txn.ResolveField(2, 0);
			txn.NoteOrdered(2, new CPos(52, 6), 390, 2390, false);
			txn.NoteReceipt(new CPos(52, 6), 400);
			Assert.That(txn.TakeMisses(5000, 750).Select(m => m.YardId), Is.EqualTo(new[] { 1u }));
		}

		[Test]
		public void TheFartherScanIsPacedPerYardBacksOffAfterAnEmptyPassAndStopsAtAnOrder()
		{
			var txn = new ExpansionRefineryTxn();
			Assert.That(txn.FartherScanDue(1, 100, 50), Is.False, "no record, no scan");
			txn.Open(1, 10, new CPos(5, 5), new CPos(9, 9), false, 100);
			Assert.That(txn.FartherScanDue(1, 100, 50), Is.True);
			Assert.That(txn.FartherScanDue(1, 149, 50), Is.False);
			Assert.That(txn.FartherScanDue(1, 150, 50), Is.True);

			// A whole pass found nothing: the next pass waits (review 474822cf N2).
			txn.FartherBackOff(1, 400);
			Assert.That(txn.FartherScanDue(1, 399, 50), Is.False);
			Assert.That(txn.FartherScanDue(1, 400, 50), Is.True);

			txn.NoteOrdered(1, new CPos(8, 8), 410, 2410, true);
			Assert.That(txn.FartherScanDue(1, 500, 50), Is.False, "no new search while the order is out");
			txn.NoteReceipt(new CPos(8, 8), 420);
			Assert.That(txn.FartherScanDue(1, 900, 50), Is.False, "nor after the refinery stands");

			var planner = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpRefTxn.cs");
			Assert.That(planner, Does.Contain("if (blocker == ExpansionRefineryTxn.BlockerNoFartherSite)"));
			Assert.That(ExpansionRefineryTxn.BlockerNoFartherSite, Is.EqualTo("no_site_in_yard_build_area"), "the queue manager reports this exact word");
		}

		[Test]
		public void AnOrderStaysPendingOrIsLostAndALostOneReopensTheYard()
		{
			var site = new CPos(44, 41);

			// Pending: inside the window with no refinery yet; nothing is placed and the record stays.
			var pending = new ExpansionRefineryTxn();
			pending.Open(1, 10, new CPos(39, 39), new CPos(45, 40), true, 1000);
			Assert.That(pending.SettleOrder(1, 1100), Is.EqualTo(ExpansionRefineryTxn.OrderOutcome.None), "nothing ordered, nothing to settle");
			Assert.That(pending.NoteOrdered(1, site, 1200, 1500, true), Is.True);
			Assert.That(pending.OrderPending(1), Is.True, "no second want while the order is out");
			Assert.That(pending.SettleOrder(1, 1499), Is.EqualTo(ExpansionRefineryTxn.OrderOutcome.Pending));
			Assert.That(pending.Get(1).PlacedTick, Is.EqualTo(-1));

			// Lost: the window ended with no receipt; the record is open again and the miss is reported with its cause.
			var lost = new ExpansionRefineryTxn();
			lost.Open(1, 10, new CPos(39, 39), new CPos(45, 40), true, 1000);
			lost.NoteOrdered(1, site, 1200, 1500, true);
			Assert.That(lost.TakeMisses(1400, 750), Is.Empty);
			Assert.That(lost.SettleOrder(1, 1500), Is.EqualTo(ExpansionRefineryTxn.OrderOutcome.Lost));
			Assert.That(lost.OrderPending(1), Is.False);
			Assert.That((lost.Get(1).PlacedTick, lost.Get(1).Farther, lost.Get(1).Blocker), Is.EqualTo((-1, false, ExpansionRefineryTxn.BlockerOrderLost)));
			Assert.That(lost.FartherScanDue(1, 1500, 5), Is.True, "the search runs again");
			Assert.That(lost.TakeMisses(1751, 750).Select(m => m.Blocker), Is.EqualTo(new[] { ExpansionRefineryTxn.BlockerOrderLost }));
			Assert.That(lost.NoteOrdered(1, site, 1800, 2100, true), Is.True, "a second order can be placed");
			Assert.That(lost.NoteReceipt(site, 1810), Is.Not.Null, "and its receipt lands");

			var txn = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpRefTxn.cs");
			var commit = txn.Substring(txn.IndexOf("void IBotExpansionTargetProvider.RefineryHandoffFartherCommitted(", StringComparison.Ordinal));
			commit = commit.Substring(0, commit.IndexOf("// Observation only (BOT-DECISION-LOG)", StringComparison.Ordinal));
			Assert.That(commit, Does.Not.Contain("Retire("), "an order is not a refinery: the handoff is not ended at the order");
			Assert.That(txn, Does.Contain("if (placed.Farther)\n\t\t\t\t\t\tyardRefineryHandoff.Retire(placed.YardId);"), "the receipt ends a farther handoff");
			Assert.That(txn, Does.Contain("return !refineryTxn.OrderPending(producerId) && !ResourceFieldServedOrPending(field);"));
		}

		[Test]
		public void ARecordLivesExactlyAsLongAsItsYard()
		{
			var txn = new ExpansionRefineryTxn();
			txn.Open(1, 10, new CPos(5, 5), new CPos(9, 9), false, 100);
			txn.Open(2, 11, new CPos(50, 5), new CPos(55, 9), false, 100);
			txn.Open(3, 12, new CPos(80, 5), new CPos(85, 9), false, 100);
			txn.NoteOrdered(2, new CPos(52, 6), 290, 2290, false);
			txn.NoteReceipt(new CPos(52, 6), 300);

			txn.Prune(new HashSet<uint> { 1, 2 });
			Assert.That(txn.Records.Select(r => r.YardId), Is.EqualTo(new[] { 1u, 2u }), "a lost yard drops its record; a placed one stays (it is still a defence objective)");

			// R_EXP_REF_TXN_01 delta F2: a reported miss is not an end. The yard still has no refinery, so the farther search still runs.
			txn.ResolveField(1, 0);
			Assert.That(txn.TakeMisses(1751, 750).Select(m => m.YardId), Is.EqualTo(new[] { 1u }));
			txn.Prune(new HashSet<uint> { 1, 2 });
			Assert.That(txn.FartherScanDue(1, 4001, 5), Is.True);

			txn.Prune(null);
			Assert.That(txn.Count, Is.EqualTo(2), "no census, no drop");
			txn.Prune(new HashSet<uint>());
			Assert.That(txn.Count, Is.EqualTo(0));
		}

		[Test]
		public void AFailedBindingIsTriedAgainUntilTheHandoffHoldsTheField()
		{
			// S5 section 2: the field was marked resolved before the bind succeeded, so a conflict lost its retry.
			var txn = new ExpansionRefineryTxn();
			txn.Open(1, 10, new CPos(5, 5), new CPos(9, 9), false, 100);
			Assert.That(txn.BindRetryDue(1, 100, 75), Is.True, "the first try is at once");
			txn.ResolveField(1, -1);
			Assert.That((txn.Get(1).FieldResolved, txn.Get(1).Blocker), Is.EqualTo((false, ExpansionRefineryTxn.BlockerUnbound)));
			Assert.That(txn.BindRetryDue(1, 174, 75), Is.False, "paced");
			Assert.That(txn.BindRetryDue(1, 175, 75), Is.True);

			txn.ResolveField(1, 3);
			txn.NoteBound(1, false, 175);
			Assert.That((txn.Get(1).Field, txn.Get(1).Bound, txn.Get(1).Blocker), Is.EqualTo((3, false, ExpansionRefineryTxn.BlockerFieldReserved)));
			Assert.That(txn.BindRetryDue(1, 250, 75), Is.True, "a field another yard holds is tried again");

			txn.ResolveField(1, 4);
			txn.NoteBound(1, true, 250);
			Assert.That((txn.Get(1).Field, txn.Get(1).Bound), Is.EqualTo((4, true)), "the field model may differ at the next try");
			Assert.That(txn.BindRetryDue(1, 9000, 75), Is.False, "bound: no more tries");
			txn.ResolveField(1, 7);
			Assert.That(txn.Get(1).Field, Is.EqualTo(4), "a bound field is final");

			var handoff = new ExpansionYardRefineryHandoff();
			handoff.Bind(50, 4);
			handoff.Bind(51, 4);
			Assert.That(handoff.FieldFor(51), Is.Null, "the handoff refuses a field another yard holds");
			handoff.Retire(50);
			handoff.Bind(51, 4);
			Assert.That(handoff.FieldFor(51), Is.EqualTo(4), "and takes it at a later try");

			var planner = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpRefTxn.cs");
			Assert.That(planner, Does.Contain("foreach (var r in refineryTxn.Records.Where(r => !r.Bound && r.PlacedTick < 0).ToArray())"));
			Assert.That(planner, Does.Contain("refineryTxn.NoteBound(r.YardId, yardRefineryHandoff.FieldFor(r.YardId) == field, now);"));
		}

		[Test]
		public void ASharedQueueServesTheBoundYardsOneAtATimeOldestDeployFirst()
		{
			// The lobby default is Queue Type = Hybrid: buildings come from the queue of the PLAYER actor, which is no yard. Keyed on the producer alone, the
			// yard's want never matched, and its field was reserved from the only queue that could build on it.
			var rules = Source("../packaging/player.yaml");
			Assert.That(rules, Does.Contain("\t\tID: queuetype\n"));
			Assert.That(rules, Does.Contain("\t\tDefault: hybridproductionqueues\n"), "the default this test is about");
			Assert.That(rules, Does.Contain("\tClassicProductionQueue@BUILDING:\n"), "the building queue of the player actor");

			var txn = new ExpansionRefineryTxn();
			Assert.That(txn.NextForSharedQueue(100, _ => true), Is.Null);
			txn.Open(5, 10, new CPos(5, 5), new CPos(9, 9), false, 300);
			txn.Open(6, 11, new CPos(50, 5), new CPos(55, 9), true, 200);
			txn.Open(7, 12, new CPos(80, 5), new CPos(85, 9), false, 200);
			Assert.That(txn.NextForSharedQueue(400, _ => true).YardId, Is.EqualTo(6u), "the oldest deploy, then the lower yard id");
			Assert.That(txn.NextForSharedQueue(400, r => r.YardId != 6).YardId, Is.EqualTo(7u), "a yard that does not want (unbound, field served) is passed");
			Assert.That(txn.NextForSharedQueue(400, null), Is.Null);

			txn.NoteOrdered(6, new CPos(52, 6), 400, 2400, false);
			Assert.That(txn.NextForSharedQueue(401, _ => true).YardId, Is.EqualTo(7u), "an order is out: the next yard");
			txn.FartherBackOff(7, 700);
			Assert.That(txn.NextForSharedQueue(699, _ => true).YardId, Is.EqualTo(5u), "a yard in back-off does not hold the shared queue");
			Assert.That(txn.NextForSharedQueue(700, _ => true).YardId, Is.EqualTo(7u));
			txn.NoteReceipt(new CPos(52, 6), 410);
			txn.NoteOrdered(7, new CPos(82, 6), 700, 2700, true);
			txn.NoteReceipt(new CPos(82, 6), 710);
			txn.NoteOrdered(5, new CPos(7, 6), 720, 2720, false);
			txn.NoteReceipt(new CPos(7, 6), 730);
			Assert.That(txn.NextForSharedQueue(800, _ => true), Is.Null, "every yard has its refinery");

			var planner = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpRefTxn.cs");
			Assert.That(planner, Does.Contain("if (producer == null || (constructionYardTypes != null && constructionYardTypes.Contains(producer.Info.Name)))\n\t\t\t\treturn producerId;"),
				"a construction yard is its own producer (Multi queues): its queue is never lent to another yard");
			Assert.That(planner, Does.Contain("r => yardRefineryHandoff.FieldFor(r.YardId) is int field && !ResourceFieldServedOrPending(field), Math.Max(1, Info.AnchorClaimPendingTicks),\n\t\t\t\tMath.Max(1, Info.ExpRefTxnSharedYieldTicks));"));

			var queue = Source("CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(queue, Does.Contain("var txnYardId = txnLaw != null && txnYard != null ? txnLaw.RefineryHandoffYard(txnYard.ActorID, out _) : 0;"), "the want is asked for the served yard");
			Assert.That(queue, Does.Contain("var servedYard = law.RefineryHandoffYard(producer.ActorID, out var servedCell);"), "and so is the placement");
			Assert.That(queue, Does.Contain("near ??= handoffCell;"));
			Assert.That(Source("CA/Traits/BotModules/IBotExpansionTargetProvider.cs"), Does.Contain("uint RefineryHandoffYard(uint producerId, out CPos yardCell)\n\t\t{\n\t\t\tyardCell = default;\n\t\t\treturn producerId;\n\t\t}"),
				"no provider or switch off = the producer itself");
		}

		[Test]
		public void AHeldOlderYardYieldsTheSharedQueueAndAPickedRefineryGoesToTheYardItWasPickedFor()
		{
			// Review R_EXP_REF_TXN_01_1D474E8F_01 F1: yard A is the oldest and its want is held (unsafe field); yard B is safe. B must get the queue.
			var txn = new ExpansionRefineryTxn();
			txn.Open(1, 10, new CPos(5, 5), new CPos(9, 9), false, 100);
			txn.Open(2, 11, new CPos(50, 5), new CPos(55, 9), false, 200);
			Assert.That(txn.NextForSharedQueue(300, _ => true, 2000).YardId, Is.EqualTo(1u));

			Assert.That(ExpansionRefineryTxn.HeldBlocker("gate_UnsafeField"), Is.True);
			Assert.That(ExpansionRefineryTxn.HeldBlocker("gate_MaxRefineries"), Is.True);
			Assert.That(ExpansionRefineryTxn.HeldBlocker(ExpansionRefineryTxn.BlockerNoPick), Is.True);
			Assert.That(ExpansionRefineryTxn.HeldBlocker(ExpansionRefineryTxn.BlockerPicked), Is.False);
			Assert.That(ExpansionRefineryTxn.HeldBlocker("power_first"), Is.False, "a power plant first is progress");
			Assert.That(ExpansionRefineryTxn.HeldBlocker("no_flush_site"), Is.False, "a placement try is not a held want");
			Assert.That(ExpansionRefineryTxn.HeldBlocker(null), Is.False);

			txn.SharedYield(1, 375);
			Assert.That(txn.NextForSharedQueue(300, _ => true, 2000).YardId, Is.EqualTo(2u), "the held older yard does not block the safe younger one");
			Assert.That(txn.NextForSharedQueue(374, _ => true, 2000).YardId, Is.EqualTo(2u));
			Assert.That(txn.NextForSharedQueue(375, _ => true, 2000).YardId, Is.EqualTo(1u), "after the window the older yard is asked again");

			// The queue picked a refinery for B while A yielded. A's window ends before the item is ready: the item still goes to B.
			txn.SharedYield(1, 375);
			txn.NotePicked(2, 310, 2000);
			txn.NotePicked(2, 320, 2000);
			Assert.That((txn.Get(2).PickedTick, txn.Get(2).PickSeenTick), Is.EqualTo((310, 320)), "a pick is reported every sweep; the first report stands, the last is kept");
			Assert.That(txn.NextForSharedQueue(900, _ => true, 2000).YardId, Is.EqualTo(2u), "the picked refinery is placed for the yard it was picked for");
			Assert.That(txn.NextForSharedQueue(2320, _ => true, 2000).YardId, Is.EqualTo(2u));
			Assert.That(txn.NextForSharedQueue(2321, _ => true, 2000).YardId, Is.EqualTo(1u), "a pick that never became an order ends with its age");

			// Review R_EXP_REF_TXN_01_70F14356_01 F1: a pick that is offered every sweep and never queued is no pin. Only silence (the item is in the queue) pins.
			var offered = new ExpansionRefineryTxn();
			offered.Open(1, 10, new CPos(5, 5), new CPos(9, 9), false, 100);
			offered.Open(2, 11, new CPos(50, 5), new CPos(55, 9), false, 200);
			offered.SharedYield(1, 325);
			for (var t = 300; t <= 5000; t += 10)
			{
				offered.NotePicked(2, t, 2000);
				if (t >= 325)
					Assert.That(offered.NextForSharedQueue(t + 5, _ => true, 2000, 75).YardId, Is.EqualTo(1u), $"tick {t}: the never-queued pick of yard 2 does not hold the queue");
			}

			Assert.That(offered.Get(2).PickedTick, Is.EqualTo(300), "one run of reports, never re-armed");
			Assert.That(offered.NextForSharedQueue(5075, _ => true, 2000, 75).YardId, Is.EqualTo(1u), "inside the quiet window: still no pin");
			Assert.That(offered.NextForSharedQueue(5076, _ => true, 2000, 75).YardId, Is.EqualTo(2u), "the reports stopped: the refinery is in the queue, and it is yard 2's");
			Assert.That(offered.NextForSharedQueue(7001, _ => true, 2000, 75).YardId, Is.EqualTo(1u), "and a pin ends with its age");
			offered.NotePicked(2, 7100, 2000);
			Assert.That(offered.Get(2).PickedTick, Is.EqualTo(7100), "a report after a long silence is a new run");

			// The order ends the pick; a back-off ends it too; a held want has no pick.
			txn.NoteOrdered(2, new CPos(52, 6), 900, 2900, false);
			Assert.That(txn.Get(2).PickedTick, Is.EqualTo(-1));
			txn.NotePicked(1, 950, 2000);
			txn.FartherBackOff(1, 1200);
			Assert.That(txn.Get(1).PickedTick, Is.EqualTo(-1));
			txn.NotePicked(1, 1300, 2000);
			txn.SharedYield(1, 1400);
			Assert.That(txn.Get(1).PickedTick, Is.EqualTo(-1));
			Assert.That(txn.NextForSharedQueue(1350, _ => true, 2000), Is.Null, "A yields, B has its order out");

			var planner = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpRefTxn.cs");
			Assert.That(planner, Does.Contain("if (blocker == ExpansionRefineryTxn.BlockerPicked)\n\t\t\t\trefineryTxn.NotePicked(producerId, world.WorldTick, Math.Max(1, Info.AnchorClaimPendingTicks));"));
			Assert.That(planner, Does.Contain("else if (ExpansionRefineryTxn.HeldBlocker(blocker))\n\t\t\t\trefineryTxn.SharedYield(producerId, world.WorldTick + Math.Max(1, Info.ExpRefTxnSharedYieldTicks));"));
			var queue = Source("CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(queue, Does.Contain("pick == refinery ? \"picked_in_queue\" : pick != null ? \"power_first\" : \"no_pick\""), "the words the planner reads");
			Assert.That(Source("CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.RefineryWant.cs"), Does.Contain("\"gate_\" + gate"));
		}

		[Test]
		public void ABoundFieldIsNeverReservedAgainstASharedQueueWithTheRowOnOrOff()
		{
			// Orchestrator ruling 12-08: under the Single and Hybrid queue types the player queue is the only building queue. A field bound to a yard must not be
			// locked away from it, whether exp_ref_txn is on or off (the lock was on master for lease-matched yards).
			var handoff = new ExpansionYardRefineryHandoff();
			handoff.Bind(30, 4);
			Assert.That(handoff.ReservedForOtherYard(4, 31), Is.True);
			Assert.That(handoff.ReservedAgainst(4, 31, true), Is.True, "another yard's own queue stays off the field");
			Assert.That(handoff.ReservedAgainst(4, 30, true), Is.False, "the owning yard");
			Assert.That(handoff.ReservedAgainst(4, 999, false), Is.False, "a shared queue (no yard) is never locked out");
			Assert.That(handoff.ReservedAgainst(5, 999, false), Is.False);

			var planner = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			var gate = planner.Substring(planner.IndexOf("bool HandoffReservedAgainst(int fieldId, uint producerId)", StringComparison.Ordinal));
			gate = gate.Substring(0, gate.IndexOf("void IBotExpansionTargetProvider.RefineryHandoffPlacementFailed(", StringComparison.Ordinal));
			Assert.That(gate, Does.Not.Contain("ExpRefTxnOn"), "not behind the row: the lock-out is a bug with the row off too");
			Assert.That(gate, Does.Contain("var isYard = producer == null || constructionYardTypes == null || constructionYardTypes.Contains(producer.Info.Name);"),
				"no producer or an unknown one stays reserved, as before");
			Assert.That(planner, Does.Contain("&& !HandoffReservedAgainst(claimFieldId, producerId);"));
			Assert.That(planner, Does.Contain("|| HandoffReservedAgainst(ResourceFieldIdForAnchor(i), producerId),"));
			Assert.That(System.Text.RegularExpressions.Regex.Matches(planner, "yardRefineryHandoff\\.ReservedForOtherYard\\(").Count, Is.EqualTo(1), "only inside the gate");
		}

		[Test]
		public void TheHandoffListsForgetAnExactlyPairedYardAndCountFailedOffers()
		{
			var handoff = new ExpansionYardRefineryHandoff();
			handoff.ObserveYards(Array.Empty<ExpansionYardRefineryHandoff.Yard>());
			handoff.NoteEndedLease(new ExpansionYardRefineryHandoff.Lease(20, new CPos(20, 20), 100));
			handoff.NoteNewYards(new[] { new ExpansionYardRefineryHandoff.Yard(30, new CPos(22, 20)) }, 100);
			handoff.Consume(30, 20);
			Assert.That(handoff.MatchPending(100, 1, 4, 50), Is.Empty, "the distance matcher must not pair what the transform already paired");

			handoff.Bind(30, 4);
			Assert.That(handoff.FailureCount(30), Is.EqualTo(0));
			handoff.PlacementFailed(30, 110);
			handoff.PlacementFailed(30, 120);
			Assert.That(handoff.FailureCount(30), Is.EqualTo(2));
			handoff.PlacementCommitted(30);
			Assert.That(handoff.FailureCount(30), Is.EqualTo(0));
		}

		[Test]
		public void ThePlannerPairsATeamClaimedMcvAndTheCensusRunsBeforeTheDistanceMatcher()
		{
			var txn = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpRefTxn.cs");
			Assert.That(txn, Does.Contain("foreach (var id in mcvLeases.Ids())"), "a local lease");
			Assert.That(txn, Does.Contain("foreach (var kv in expansionMcvSites)"), "a team claim (it holds no local lease)");
			Assert.That(txn, Does.Contain("if (found != 1 || refineryTxn.Get(a.ActorID) != null)"), "exactly one MCV, or no record");
			Assert.That(txn, Does.Contain("mcv.IsInWorld, mcv.WillDispose, mcv.Owner == player, t.IntoActor, yard.Info.Name"));
			Assert.That(txn, Does.Contain("void TxnActorAdded(Actor a)\n\t\t{\n\t\t\tif (a.Owner != player)\n\t\t\t\treturn;"), "own actors only (fog-honest)");

			var planner = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			var census = planner.IndexOf("RefineryTxnCensus(yardObservations, liveYardIds);", StringComparison.Ordinal);
			var matcher = planner.IndexOf("yardRefineryHandoff.MatchPending(world.WorldTick,", StringComparison.Ordinal);
			var sweep = planner.IndexOf("yardRefineryHandoff.NoteEndedLease(", StringComparison.Ordinal);
			Assert.That(sweep, Is.GreaterThanOrEqualTo(0));
			Assert.That(census, Is.GreaterThan(sweep), "after the lease sweep noted its ended leases");
			Assert.That(matcher, Is.GreaterThan(census), "before the distance matcher");
			Assert.That(planner, Does.Contain("HookRefineryTxn(info);"));
			Assert.That(Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpandFix.cs"), Does.Contain("UnhookRefineryTxn();"));
		}

		[Test]
		public void TheQueueWantIsFieldMatchedAndTheFartherTierComesAfterTheFlushTier()
		{
			var provider = Source("CA/Traits/BotModules/IBotExpansionTargetProvider.cs");
			Assert.That(provider, Does.Contain("bool RefineryHandoffWanted(uint producerId) => false;"), "no provider or switch off = the old path");
			Assert.That(provider, Does.Contain("IReadOnlyCollection<CPos> RefineryHandoffFartherCells(uint producerId, bool nearTried) => null;"));
			Assert.That(provider, Does.Contain("int RefineryHandoffFartherRadius => 0;"));

			var queue = Source("CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(queue, Does.Contain("if (adequacy != RefineryAdequacy.Inadequate && !(handoffWanted && adequacy == RefineryAdequacy.Met))"),
				"only the global 'met' verdict is passed; no types, no power plant and no yard still hold");
			Assert.That(queue, Does.Contain("&& !queue.AllQueued().Any(i => baseBuilder.Info.RefineryTypes.Contains(i.Item)) //"), "one refinery per yard");

			// S5 fix round: the old producer's prebuilt refinery and the new yard's want are one refinery, and one transaction.
			Assert.That(queue, Does.Contain("&& !YardHasPrebuiltRefinery(txnYardId);"));
			Assert.That(queue, Does.Contain("d.DeployedYard?.ActorID == yardId || d.Mcv?.ActorID == yardId || d.Mcv?.ReplacedByActor?.ActorID == yardId"));
			Assert.That(queue, Does.Contain("var handoffYard = demand != null && demand.Deployed && demand.DeployedYard != null ? demand.DeployedYard : producer;"));
			Assert.That(queue, Does.Contain("var handoffField = law.RefineryHandoffField(handoffId);"));
			Assert.That(queue, Does.Contain("if (!law.RefineryClaimMatchesHandoff(handoffId, reserved))"));
			Assert.That(queue, Does.Contain("if (!handoffWanted)\n\t\t\t\t\treturn RefineryHeld(RefineryGate.Economy);"), "the interval gate does not hold the yard's own refinery");
			Assert.That(queue, Does.Contain("refineryHeldYard = handoffWanted ? txnYardId : null;"));
			Assert.That(Source("CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.RefineryWant.cs"),
				Does.Contain("baseBuilder.RefineryLawProvider()?.RefineryHandoffBlocked(heldYard, \"gate_\" + gate);"), "every holding gate (the refinery limit too) is reported");

			var bound = queue.IndexOf("if (handoffBound)\n\t\t\t\t\t\t{\n\t\t\t\t\t\t\t// EXP-REF-TXN-01", StringComparison.Ordinal);
			var ladder = queue.IndexOf("claim ??= law.NextRefineryClaim(handoffId, near);", StringComparison.Ordinal);
			var widened = queue.IndexOf("var fallback = law.PollRefineryFallbackSite(producer, actorType, distanceToBaseIsImportant, out var fallbackSite);", StringComparison.Ordinal);
			Assert.That(ladder, Is.GreaterThanOrEqualTo(0));
			Assert.That(bound, Is.GreaterThan(ladder), "the flush offers first");
			Assert.That(widened, Is.GreaterThan(bound), "a bound yard never reaches the other-field fallback");
			var tier = queue.Substring(bound, widened - bound);
			Assert.That(tier, Does.Contain("law.RefineryHandoffFartherCommitted(handoffId, farther.Value);"));
			Assert.That(tier, Does.Contain("fartherWrapped ? \"no_site_in_yard_build_area\" : \"farther_scan_running\""), "an explicit, reported failure, only after a whole pass");

			// R_EXP_REF_TXN_01 F1 + S5 fix round: the farther search is bounded per call, its preparation too.
			var scan = queue.Substring(queue.IndexOf("CPos? HandoffFartherPlacement(", StringComparison.Ordinal));
			var prepare = scan.Substring(scan.IndexOf("static void FartherPrepare(", StringComparison.Ordinal));
			prepare = prepare.Substring(0, prepare.IndexOf("// Find the buildable cell that is closest to pos", StringComparison.Ordinal));
			scan = scan.Substring(0, scan.IndexOf("FartherScan FartherBegin(", StringComparison.Ordinal));
			Assert.That(queue, Does.Contain("const int FartherCellsPerCall = 48;"));
			Assert.That(queue, Does.Contain("const int FartherPrepCellsPerCall = 128;"));
			Assert.That(queue, Does.Contain("const int FartherFieldSample = 64;"));
			Assert.That(scan, Does.Contain("fartherScans[key] = FartherBegin(yardCell, fieldCells, radius);\n\t\t\t\treturn null;"), "the call that starts a pass tests nothing");
			Assert.That(scan, Does.Contain("FartherPrepare(scan, yardCell);\n\t\t\t\treturn null;"), "a preparation step tests nothing");
			Assert.That(scan, Does.Contain("var grant = RanksCrawl(actorType) ? Math.Min(FartherCellsPerCall, ClaimLeft()) : FartherCellsPerCall;").And.Contain("var end = Math.Min(scan.Cells.Count, scan.Cursor + grant);"));
			Assert.That(scan, Does.Contain("for (var i = scan.Cursor; i < end; i++)"), "the legality tests run from the cursor, never over the whole list");
			Assert.That(scan, Does.Not.Contain("FindTilesInAnnulus"), "the ring is listed once per pass");
			Assert.That(scan, Does.Not.Contain(".Sort("), "no sort in a test step");
			Assert.That(scan, Does.Not.Contain("fartherScans.Clear()"), "a full table drops one stale pass, never the passes of live yards");
			Assert.That(scan, Does.Contain("scan.Cursor = end;"));
			Assert.That(prepare, Does.Contain("var end = Math.Min(scan.Ring.Count, scan.Prepared + FartherPrepCellsPerCall);"));
			Assert.That(prepare, Does.Contain("if (end < scan.Ring.Count)\n\t\t\t\treturn;"), "the one sort runs only after the last cell is scored");

			// S5 fix round: a farther site needs a route from its dock to the yard's own field.
			Assert.That(provider, Does.Contain("bool RefineryHandoffSiteReachesField(uint producerId, CPos dock) => true;"));
			Assert.That(scan, Does.Contain("if (law != null && !law.RefineryHandoffSiteReachesField(yardId, dock))\n\t\t\t\t\t\tcontinue;"));
			var txnSource = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpRefTxn.cs");
			Assert.That(txnSource, Does.Contain("if (DomainReaches(spec.Locomotor, dock, cells[i], false))"), "the cheap domain query, no path search");
			Assert.That(txnSource, Does.Contain("var limit = Math.Min(cells.Count, FartherRouteFieldCells);"), "bounded");
			Assert.That(tier, Does.Contain("return (null, null, 0);"), "the item stays held");
		}

		[Test]
		public void ANewExpansionYardIsADefenceObjectiveWithoutARefineryOrASeenThreat()
		{
			var txn = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpRefTxn.cs");
			Assert.That(txn, Does.Contain("objectives.Add(new ExpansionRefineryDefence.Refinery(r.YardId, r.YardCell, r.YardCell, true, true));"), "persistent");
			Assert.That(txn, Does.Not.Contain("RefineryTxnKeepTicks"), "no window: the objective lives as long as the yard");

			var planner = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("txnDefenceYardCells = RefineryTxnDefenceObjectives(expansionRefineries);\n\t\t\t\tUpdateExpansionRefineryDefence(expansionRefineries, defence, objectiveDefences);"));
			Assert.That(planner, Does.Contain("txnDefenceYardCells != null && txnDefenceYardCells.Contains(c) ? Math.Max(1, threatProviders.MergedThreatAt(c)) : threatProviders.MergedThreatAt(c)"));

			// The existing selector: an operational objective with a threat above zero and no cover is picked.
			var defence = new ExpansionRefineryDefence();
			var yard = new CPos(60, 60);
			var objectives = new[] { new ExpansionRefineryDefence.Refinery(500, yard, yard, true) };
			var none = Array.Empty<(CPos Cell, int Value)>();
			Assert.That(defence.Select(objectives, 1000, 3000, 6, 100, none, _ => 0), Is.Null, "the old rule: no seen threat, no defence");
			Assert.That(defence.Select(objectives, 1000, 3000, 6, 100, none, _ => 1), Is.EqualTo((500u, yard)), "the floor threat of a new yard asks for one");
			Assert.That(defence.Select(objectives, 1000, 3000, 6, 100, new[] { (new CPos(61, 61), 100) }, _ => 1), Is.Null, "a covered yard asks for nothing");

			// S5 fix round: the yard objective stays while its cover is short. No window, no failure cap; the back-off and the cover test still hold.
			var persistent = new ExpansionRefineryDefence();
			var yardObjective = new[] { new ExpansionRefineryDefence.Refinery(500, yard, yard, true, true) };
			var refineryObjective = new[] { new ExpansionRefineryDefence.Refinery(500, yard, yard, true) };
			var windowed = new ExpansionRefineryDefence();
			Assert.That(windowed.Select(refineryObjective, 1000, 3000, 6, 100, none, _ => 1), Is.Not.Null);
			Assert.That(windowed.Select(refineryObjective, 4000, 3000, 6, 100, none, _ => 1), Is.Null, "the old rule for a refinery: the window ends");
			Assert.That(persistent.Select(yardObjective, 1000, 3000, 6, 100, none, _ => 1), Is.EqualTo((500u, yard)));
			Assert.That(persistent.Select(yardObjective, 90000, 3000, 6, 100, none, _ => 1), Is.EqualTo((500u, yard)), "long after the window, still uncovered: still asked");
			for (var i = 0; i < 5; i++)
				persistent.Failed(500, 90000, 200);
			Assert.That(persistent.Select(yardObjective, 90100, 3000, 6, 100, none, _ => 1), Is.Null, "a failure backs off");
			Assert.That(persistent.Select(yardObjective, 90200, 3000, 6, 100, none, _ => 1), Is.EqualTo((500u, yard)), "but never ends the objective");
			Assert.That(persistent.Select(yardObjective, 90200, 3000, 6, 100, new[] { (new CPos(61, 61), 100) }, _ => 1), Is.Null, "cover ends the ask");
		}
	}
}
