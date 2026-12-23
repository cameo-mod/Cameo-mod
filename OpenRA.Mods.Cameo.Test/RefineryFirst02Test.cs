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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// REFINERY-FIRST-01, second part: rows ref_flush_empty_01 and ref_one_order_01 (USER games of 12-23). Pure rules and source pins of the wiring.
	[TestFixture]
	public class RefineryFirst02Test
	{
		const string Ca = "mods/CA/Traits/BotModules/";
		const string Cameo = "mods/Cameo/Traits/BotModules/";
		static readonly CVec[] OneCell = { new(0, 0) };

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheTargetScanUsesTheLawFieldNearestTheTargetCentre()
		{
			// The resource map lists the middle field as number 7; the law's components list it as number 1. Index 7 of the law list is another field, or nothing.
			var fields = new List<RefineryField>
			{
				new(0, new List<CPos> { new(10, 40), new(11, 40) }),
				new(1, new List<CPos> { new(44, 29), new(45, 29) }),
				new(2, new List<CPos> { new(80, 10) })
			};
			Assert.That(ExpansionPlannerBotModule.NearestLawField(fields, new CPos(44, 30)), Is.EqualTo(1));
			Assert.That(ExpansionPlannerBotModule.NearestLawField(fields, new CPos(79, 12)), Is.EqualTo(2));
			Assert.That(ExpansionPlannerBotModule.NearestLawField(new List<RefineryField>(), new CPos(44, 30)), Is.EqualTo(-1));
			Assert.That(ExpansionPlannerBotModule.NearestLawField(null, new CPos(44, 30)), Is.EqualTo(-1));

			var flush = Source(Cameo + "ExpansionPlannerBotModule.RefineryFlush.cs");
			Assert.That(flush, Does.Contain("long FlushFieldKey(int targetIndex) => RefineryFlushSites.Key(0, FlushLawField(targetIndex));"), "every reader of the target's verdict goes through the same key");
			Assert.That(flush, Does.Contain("if (!flushEmptyArmed || !flushTargetCentres.TryGetValue(targetIndex, out var centre))\n\t\t\t\treturn targetIndex;"), "row off = build 3");
			Assert.That(flush, Does.Contain("budget -= FlushPrepareAndStep(FlushFieldKey(target.Index), fields[lawField].Cells, buildingTiles, budget);"));
			Assert.That(flush, Does.Not.Contain("fields[target.Index]"));
			Assert.That(flush, Does.Contain("flushEmptyArmed = baseBuilders?.FirstOrDefault(t => t.IsTraitEnabled())?.RefFlushEmptyArmed == true;\n\t\t\tflushSites.EmptyIsPending = flushEmptyArmed;"));
		}

		[Test]
		public void ANoneFromAnEmptyCandidateListIsNoProof()
		{
			Assert.That(RefineryFlushSites.EmptyNone(true, RefineryFlushVerdict.None, 0), Is.True, "t6751: None, candidates 0, tested 0");
			Assert.That(RefineryFlushSites.EmptyNone(true, RefineryFlushVerdict.None, 1), Is.False, "a tested list that found nothing is a proof");
			Assert.That(RefineryFlushSites.EmptyNone(true, RefineryFlushVerdict.Placeable, 0), Is.False);
			Assert.That(RefineryFlushSites.EmptyNone(false, RefineryFlushVerdict.None, 0), Is.False, "row off = build 3");
		}

		static void Scan(RefineryFlushSites s, long key, List<CPos> field, List<CPos> near, int budget)
		{
			s.BeginReplan();
			s.Prepare(key, field, RefineryFlushSites.CellsKeyOf(field), near, RefineryFlushSites.CellsKeyOf(near), 2);
			s.Step(key, _ => RefineryFlushSites.Illegal, budget);
		}

		[Test]
		public void TheVerdictRemembersTheListItWasFinishedOn()
		{
			var key = RefineryFlushSites.Key(0, 1);
			var field = new List<CPos> { new(10, 10), new(11, 10) };
			var near = new List<CPos> { new(14, 10) };
			var none = new List<CPos>();

			// (a) A real None (candidates tested, all refused), then the forward building dies: the list is rebuilt empty and the scan finishes on it at once.
			var s = new RefineryFlushSites { EmptyIsPending = true };
			s.UseType("proc", OneCell);
			Scan(s, key, field, near, RefineryFlushSites.MaxCandidates);
			Assert.That(s.Stats(key).Candidates, Is.GreaterThan(0));
			Assert.That(s.Verdict(key, out _), Is.EqualTo(RefineryFlushVerdict.None), "tested and refused = a proof");
			Scan(s, key, field, none, RefineryFlushSites.MaxCandidates);
			Assert.That(s.Stats(key).Candidates, Is.EqualTo(0));
			Assert.That(s.Verdict(key, out _), Is.EqualTo(RefineryFlushVerdict.Pending), "finished on an empty list = no proof");

			// (b) The other way, with the rescan paused by the budget: the list is full again but nothing is finished on it, so the last finished verdict (the empty one) still decides.
			Scan(s, key, field, near, 0);
			Assert.That(s.Stats(key).Candidates, Is.GreaterThan(0));
			Assert.That(s.NeedsTests(key), Is.True);
			Assert.That(s.Verdict(key, out _), Is.EqualTo(RefineryFlushVerdict.Pending), "the live list size must not turn the old empty None into a proof");
			Scan(s, key, field, near, RefineryFlushSites.MaxCandidates);
			Assert.That(s.Verdict(key, out _), Is.EqualTo(RefineryFlushVerdict.None), "now tested");

			// Row off = build 3: the empty list finishes as None.
			var off = new RefineryFlushSites();
			off.UseType("proc", OneCell);
			Scan(off, key, field, none, RefineryFlushSites.MaxCandidates);
			Assert.That(off.Verdict(key, out _), Is.EqualTo(RefineryFlushVerdict.None));

			var sites = Source(Ca + "BotModuleLogic/RefineryFlushSites.cs");
			Assert.That(sites, Does.Contain("e.FinishedCapped = e.Capped;\n\t\t\t\te.FinishedCandidates = e.Candidates.Count;"));
			Assert.That(sites, Does.Contain("if (entries.TryGetValue(key, out var e) && e.HasFinished && !EmptyNone(EmptyIsPending, e.Finished, e.FinishedCandidates))"));
		}

		static List<string> Retired(Dictionary<string, int> marks, string writing, int now, bool armed, Dictionary<string, bool> legal)
		{
			var into = new List<string>();
			BaseBuilderBotModuleCA.RefOrderStale(marks, writing, now, (k, at) => BaseBuilderBotModuleCA.RefOrderHolds(armed, now, at, legal.ContainsKey(k), legal.TryGetValue(k, out var l) && l), into);
			return into;
		}

		[Test]
		public void ASiblingOrderDoesNotEraseALiveMark()
		{
			// Two ready refineries. "a" was ordered at 100; "b" is ordered while a's order is past the 24 ticks but can still land (the 25-39 window).
			var marks = new Dictionary<string, int> { ["a"] = 100, ["b"] = 90 };
			var legal = new Dictionary<string, bool> { ["a"] = true, ["b"] = true };
			Assert.That(130 - 100, Is.GreaterThan(BotQueuePendingTerminal.MaxInFlightTicks).And.LessThan(CrawlHoldCA.OrderHoldTicks));

			Assert.That(Retired(marks, "b", 130, true, legal), Is.Empty, "a's order still owns a; b's own old mark is overwritten, not retired");
			legal["a"] = false;
			Assert.That(Retired(marks, "b", 130, true, legal), Is.EqualTo(new[] { "a" }), "exit: the engine refuses a's cell");
			legal["a"] = true;
			Assert.That(Retired(marks, "b", 100 + CrawlHoldCA.OrderHoldTicks, true, legal), Is.EqualTo(new[] { "a" }), "exit: the hard limit");
			Assert.That(Retired(marks, "b", 130, false, legal), Is.EqualTo(new[] { "a" }), "row off = the build 3 prune");
			Assert.That(Retired(marks, "b", 120, false, legal), Is.Empty, "inside the 24 ticks nothing is retired, on or off");
			legal.Remove("a");
			Assert.That(Retired(marks, "b", 130, true, legal), Is.EqualTo(new[] { "a" }), "no remembered cell = the 24 ticks");
		}

		[Test]
		public void AReadyRefineryHasOneOrderWhileItCanStillLand()
		{
			// Game cf165f74: yard order at 13565, second order at 13591, the first landed at 13597. The mark of 24 ticks had lapsed by two.
			Assert.That(13591 - 13565, Is.GreaterThan(BotQueuePendingTerminal.MaxInFlightTicks));
			Assert.That(BaseBuilderBotModuleCA.RefOrderHolds(true, 13591, 13565, true, true), Is.True, "the cell is still legal: the first order owns the item");
			Assert.That(BaseBuilderBotModuleCA.RefOrderHolds(true, 13591, 13565, true, false), Is.False, "exit: the engine refuses the cell");
			Assert.That(BaseBuilderBotModuleCA.RefOrderHolds(true, 13565 + CrawlHoldCA.OrderHoldTicks, 13565, true, true), Is.False, "exit: the hard limit");
			Assert.That(BaseBuilderBotModuleCA.RefOrderHolds(false, 13591, 13565, true, true), Is.False, "row off");

			var bb = Source(Ca + "BaseBuilderBotModuleCA.cs");
			Assert.That(bb, Does.Contain("(world.WorldTick - tick <= BotQueuePendingTerminal.MaxInFlightTicks || RefOneOrderHolds(item, tick));"));
			Assert.That(bb, Does.Contain("BaseBuilderBotModuleCA.RefOrderStale(refPlacementMarks, item, now, RefOneOrderHolds, refMarkScratch);"));
			Assert.That(bb, Does.Contain("refPlacementMarks.Remove(stale);\n\t\t\t\t\trefOrderCells.Remove(stale);"), "the cell and the producer go with the mark");
			var part = Source(Ca + "BaseBuilderBotModuleCA.RefineryFirst02.cs");
			var limit = part.IndexOf("if (!RefOrderMayHold(RefOneOrderArmed, world.WorldTick, orderedAt)", StringComparison.Ordinal);
			var engine = part.IndexOf("world.CanPlaceBuilding(order.Cell", StringComparison.Ordinal);
			Assert.That(limit, Is.GreaterThanOrEqualTo(0));
			Assert.That(engine, Is.GreaterThan(limit), "the hard limit is checked before the engine is asked");
			var qm = Source(Ca + "BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(qm, Does.Contain("baseBuilder.NoteRefOrderCell(currentBuilding, location.Value, queue.Actor);\n\t\t\t\tbaseBuilder.NoteRefineryPlacementOrder(currentBuilding);"), "the sweep path");
			Assert.That(qm, Does.Contain("baseBuilder.NoteRefOrderCell(item, cell, queue.Actor);\n\t\t\tbaseBuilder.NoteRefineryPlacementOrder(item);"), "the episode path");
		}

		[Test]
		public void TheEmptyDomainRowIsDevOnlyAndBounded()
		{
			var flush = Source(Cameo + "ExpansionPlannerBotModule.RefineryFlush.cs");
			var row = flush.IndexOf("G-REF-2 empty_domain fields", StringComparison.Ordinal);
			Assert.That(row, Is.GreaterThanOrEqualTo(0));
			Assert.That(flush.LastIndexOf("#if CAMEO_DEV_LOGGING", row, StringComparison.Ordinal), Is.GreaterThan(flush.LastIndexOf("#endif", row, StringComparison.Ordinal)), "inside a DEV block");
			Assert.That(flush, Does.Contain("if (flushEmptyDev != flushEmptyLastDev)"), "one row per pass at most, only on a change");
		}

		[Test]
		public void BothRowsAreOffInCodeAndHaveTheirIds()
		{
			var info = new BaseBuilderBotModuleCAInfo();
			Assert.That(info.RefFlushEmpty01, Is.False);
			Assert.That(info.RefOneOrder01, Is.False);
			Assert.That(AblationIds.RefFlushEmpty01, Is.EqualTo("ref_flush_empty_01"));
			Assert.That(AblationIds.RefOneOrder01, Is.EqualTo("ref_one_order_01"));
		}
	}
}
