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

			Assert.That(txn.NotePlaced(7, 2100, true), Is.True);
			Assert.That(txn.NotePlaced(7, 2200, false), Is.False, "the first placement stands");
			txn.NoteBlocker(7, "gate_Economy", 2300);
			Assert.That(txn.Get(7).Blocker, Is.EqualTo("gate_MaxRefineries"), "a placed record keeps the gate that held it");
			Assert.That(txn.Get(7).Farther, Is.True);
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
			txn.NotePlaced(2, 400, false);
			Assert.That(txn.TakeMisses(5000, 750).Select(m => m.YardId), Is.EqualTo(new[] { 1u }));
		}

		[Test]
		public void TheFartherScanIsPacedPerYardAndStopsAfterThePlacement()
		{
			var txn = new ExpansionRefineryTxn();
			Assert.That(txn.FartherScanDue(1, 100, 50), Is.False, "no record, no scan");
			txn.Open(1, 10, new CPos(5, 5), new CPos(9, 9), false, 100);
			Assert.That(txn.FartherScanDue(1, 100, 50), Is.True);
			Assert.That(txn.FartherScanDue(1, 149, 50), Is.False);
			Assert.That(txn.FartherScanDue(1, 150, 50), Is.True);
			txn.NotePlaced(1, 160, true);
			Assert.That(txn.FartherScanDue(1, 500, 50), Is.False);
		}

		[Test]
		public void AFartherOrderLandsStaysPendingOrIsLostAndALostOneReopensTheYard()
		{
			var site = new CPos(44, 41);

			// Landed: the refinery stands; the placement stands.
			var landed = new ExpansionRefineryTxn();
			landed.Open(1, 10, new CPos(39, 39), new CPos(45, 40), true, 1000);
			Assert.That(landed.SettleFarther(1, 1100, true), Is.EqualTo(ExpansionRefineryTxn.FartherOutcome.None), "nothing ordered, nothing to settle");
			Assert.That(landed.NoteFartherOrdered(1, site, 1200, 1500), Is.True);
			Assert.That(landed.FartherPending(1), Is.True, "no second want while the order is pending");
			Assert.That(landed.SettleFarther(1, 1300, true), Is.EqualTo(ExpansionRefineryTxn.FartherOutcome.Landed));
			Assert.That(landed.FartherPending(1), Is.False);
			Assert.That((landed.Get(1).PlacedTick, landed.Get(1).Farther), Is.EqualTo((1200, true)));

			// Pending: inside the window with no refinery yet; the record stays placed and is not pruned.
			var pending = new ExpansionRefineryTxn();
			pending.Open(1, 10, new CPos(39, 39), new CPos(45, 40), true, 1000);
			pending.NoteFartherOrdered(1, site, 1200, 1500);
			Assert.That(pending.SettleFarther(1, 1499, false), Is.EqualTo(ExpansionRefineryTxn.FartherOutcome.Pending));
			Assert.That(pending.FartherPending(1), Is.True);
			pending.Prune(new HashSet<uint> { 1 }, 9000, 100);
			Assert.That(pending.Get(1), Is.Not.Null, "a pending order keeps its record");
			Assert.That(pending.FartherScanDue(1, 1499, 5), Is.False, "no new search while it is pending");

			// Lost: the window ended with no refinery; the record is open again and the miss is reported with its cause.
			var lost = new ExpansionRefineryTxn();
			lost.Open(1, 10, new CPos(39, 39), new CPos(45, 40), true, 1000);
			lost.NoteFartherOrdered(1, site, 1200, 1500);
			Assert.That(lost.TakeMisses(1400, 750), Is.Empty);
			Assert.That(lost.SettleFarther(1, 1500, false), Is.EqualTo(ExpansionRefineryTxn.FartherOutcome.Lost));
			Assert.That(lost.FartherPending(1), Is.False);
			Assert.That((lost.Get(1).PlacedTick, lost.Get(1).Farther, lost.Get(1).Blocker), Is.EqualTo((-1, false, ExpansionRefineryTxn.BlockerFartherLost)));
			Assert.That(lost.FartherScanDue(1, 1500, 5), Is.True, "the search runs again");
			Assert.That(lost.TakeMisses(1751, 750).Select(m => m.Blocker), Is.EqualTo(new[] { ExpansionRefineryTxn.BlockerFartherLost }));
			Assert.That(lost.NoteFartherOrdered(1, site, 1800, 2100), Is.True, "a second order can be placed");

			var txn = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpRefTxn.cs");
			var commit = txn.Substring(txn.IndexOf("void IBotExpansionTargetProvider.RefineryHandoffFartherCommitted(", StringComparison.Ordinal));
			commit = commit.Substring(0, commit.IndexOf("void RefineryTxnPlaced(", StringComparison.Ordinal));
			Assert.That(commit, Does.Not.Contain("Retire("), "an order is not a refinery: the handoff is not ended at the order");
			Assert.That(txn, Does.Contain("if (outcome == ExpansionRefineryTxn.FartherOutcome.Landed)\n\t\t\t\t\tyardRefineryHandoff.Retire(r.YardId);"));
			Assert.That(txn, Does.Contain("return !refineryTxn.FartherPending(producerId) && !ResourceFieldServedOrPending(field);"));
		}

		[Test]
		public void ARecordLivesWhileItsYardDoesAndIsDroppedAfterItsWindow()
		{
			var txn = new ExpansionRefineryTxn();
			txn.Open(1, 10, new CPos(5, 5), new CPos(9, 9), false, 100);
			txn.Open(2, 11, new CPos(50, 5), new CPos(55, 9), false, 100);
			txn.Open(3, 12, new CPos(80, 5), new CPos(85, 9), false, 100);
			txn.NotePlaced(2, 300, false);

			txn.Prune(new HashSet<uint> { 1, 2 }, 400, 1000);
			Assert.That(txn.Records.Select(r => r.YardId), Is.EqualTo(new[] { 1u, 2u }), "a lost yard drops its record");

			txn.Prune(new HashSet<uint> { 1, 2 }, 1101, 1000);
			Assert.That(txn.Records.Select(r => r.YardId), Is.EqualTo(new[] { 1u }), "a placed record is dropped after the window; an open one is kept");
		}

		[Test]
		public void AnUnplacedRecordOfALiveYardIsNeverDroppedSoTheFartherSearchStaysAlive()
		{
			// R_EXP_REF_TXN_01 delta F2: a reported miss is not an end. The yard still has no refinery.
			var txn = new ExpansionRefineryTxn();
			txn.Open(1, 10, new CPos(5, 5), new CPos(9, 9), false, 1000);
			txn.ResolveField(1, 0);
			Assert.That(txn.TakeMisses(1751, 750).Select(m => m.YardId), Is.EqualTo(new[] { 1u }));
			txn.Prune(new HashSet<uint> { 1 }, 4001, 3000);
			Assert.That(txn.Get(1), Is.Not.Null, "the yard lives and has no refinery: the record stays");
			Assert.That(txn.FartherScanDue(1, 4001, 5), Is.True, "and the farther search still runs");

			// A lost farther order after the miss was reported: still kept.
			txn.NoteFartherOrdered(1, new CPos(8, 8), 4100, 6100);
			Assert.That(txn.SettleFarther(1, 6100, false), Is.EqualTo(ExpansionRefineryTxn.FartherOutcome.Lost));
			txn.Prune(new HashSet<uint> { 1 }, 6100, 3000);
			Assert.That(txn.Get(1), Is.Not.Null);
			Assert.That(txn.FartherScanDue(1, 6100, 5), Is.True);

			txn.Prune(new HashSet<uint>(), 6200, 3000);
			Assert.That(txn.Get(1), Is.Null, "a yard that is gone drops its record");

			var planner = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpRefTxn.cs");
			Assert.That(planner, Does.Contain("if (r.YardCell == default || (long)now - r.DeployTick > RefineryTxnKeepTicks)"),
				"a record that lives as long as its yard is a defence objective only inside the window");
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
			Assert.That(txn, Does.Contain("if (a.Owner != player ||"), "own actors only (fog-honest)");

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
			Assert.That(queue, Does.Contain("&& !queue.AllQueued().Any(i => baseBuilder.Info.RefineryTypes.Contains(i.Item));"), "one refinery per yard");
			Assert.That(queue, Does.Contain("if (!handoffWanted)
					return RefineryHeld(RefineryGate.Economy);"), "the interval gate does not hold the yard's own refinery");
			Assert.That(queue, Does.Contain("refineryHeldYard = handoffWanted ? txnYard.ActorID : null;"));
			Assert.That(Source("CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.RefineryWant.cs"),
				Does.Contain("baseBuilder.RefineryLawProvider()?.RefineryHandoffBlocked(heldYard, \"gate_\" + gate);"), "every holding gate (the refinery limit too) is reported");

			var bound = queue.IndexOf("if (handoffBound)\n\t\t\t\t\t\t{\n\t\t\t\t\t\t\t// EXP-REF-TXN-01", StringComparison.Ordinal);
			var ladder = queue.IndexOf("claim ??= law.NextRefineryClaim(producer.ActorID, near);", StringComparison.Ordinal);
			var widened = queue.IndexOf("var fallback = law.PollRefineryFallbackSite(producer, actorType, distanceToBaseIsImportant, out var fallbackSite);", StringComparison.Ordinal);
			Assert.That(ladder, Is.GreaterThanOrEqualTo(0));
			Assert.That(bound, Is.GreaterThan(ladder), "the flush offers first");
			Assert.That(widened, Is.GreaterThan(bound), "a bound yard never reaches the other-field fallback");
			var tier = queue.Substring(bound, widened - bound);
			Assert.That(tier, Does.Contain("law.RefineryHandoffFartherCommitted(producer.ActorID, farther.Value);"));
			Assert.That(tier, Does.Contain("fartherWrapped ? \"no_site_in_yard_build_area\" : \"farther_scan_running\""), "an explicit, reported failure, only after a whole pass");

			// R_EXP_REF_TXN_01 F1: the farther search is bounded per call.
			var scan = queue.Substring(queue.IndexOf("CPos? HandoffFartherPlacement(", StringComparison.Ordinal));
			scan = scan.Substring(0, scan.IndexOf("List<CPos> FartherCandidates(", StringComparison.Ordinal));
			Assert.That(queue, Does.Contain("const int FartherCellsPerCall = 48;"));
			Assert.That(queue, Does.Contain("const int FartherFieldSample = 64;"));
			Assert.That(scan, Does.Contain("var end = Math.Min(scan.Cells.Count, scan.Cursor + FartherCellsPerCall);"));
			Assert.That(scan, Does.Contain("for (var i = scan.Cursor; i < end; i++)"), "the legality tests run from the cursor, never over the whole list");
			Assert.That(scan, Does.Not.Contain("FindTilesInAnnulus"), "the candidate list is built once per pass, outside the per-call loop");
			Assert.That(scan, Does.Contain("fartherScans[producer.ActorID] = (scan.Cells, end);"));
			Assert.That(tier, Does.Contain("return (null, null, 0);"), "the item stays held");
		}

		[Test]
		public void ANewExpansionYardIsADefenceObjectiveWithoutARefineryOrASeenThreat()
		{
			var txn = Source("Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpRefTxn.cs");
			Assert.That(txn, Does.Contain("objectives.Add(new ExpansionRefineryDefence.Refinery(r.YardId, r.YardCell, r.YardCell, true));"));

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
		}
	}
}
