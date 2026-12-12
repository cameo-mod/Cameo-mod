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
using System.Collections.Immutable;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// BOT-DECISION-LOG-01 WP2: the base crawl as a decision-log source (module "crawl"), one per bot.
	/// Observation only: every method reads values the crawl code already holds and writes one line through the hub's
	/// decision sink, and only while that sink is enabled (release and master keep the null sink, so nothing is built).
	/// Nothing here may change an order, a random draw or the sync hash. Records (all carry the seat):
	/// switch (crawl rows), state (every 300 ticks), decision (crawl_pick, crawl_search_yield, crawl_no_forward_cell,
	/// crawl_hold, crawl_link_claim_refused, crawl_link_wait, crawl_link_probe), order (crawl_place), outcome (accepted or refused by the engine).
	/// A pick, its order and its outcome share the link id; a link wasted at a base cell has link -1.
	/// </summary>
	public sealed class CrawlDecisionLog : IBotDecisionSource
	{
		public const string Module = "crawl";

		/// <summary>The engine shows a building on the ordered cell within this many ticks, else the order counts as refused (the DEV CRAWL-ACCEPT window).</summary>
		public const int OutcomeTimeoutTicks = 150;

		readonly BaseBuilderBotModuleCA baseBuilder;
		readonly Func<int> seatOf;
		readonly CameoLogHub hub;
		readonly List<PendingOrder> pending = new();

		int seat = -2;
		int picks;
		int yields;
		int noForward;
		int holds;
		int claimRefusals;
		int accepted;
		int refused;
		int lastPickTick = -1;
		int lastPickLink = -1;
		CPos lastPickCell;
		int lastClaimLogTick = -BotDecisionLogSchema.StatePeriodTicks;

		// CRAWL-FIX-C6 slice 0 (crawl_link_wait): the age origin is the first sweep that saw the link published (reset when a link is picked or the wanted item changes),
		// and the last written (outcome, chosen) pair with its tick, for the cadence. Log data only: nothing reads these to decide anything.
		int linkWaitSince = -1;
		string linkWaitItem;
		string linkItemSeen;
		string linkWaitLastOutcome;
		string linkWaitLastChosen;
		int linkWaitLastTick = int.MinValue / 2;

		// The item each queue is currently held on (queue actor id -> item): a hold is written once per queue and item, so two queues
		// that both hold a link do not write on every sweep. Cleared when the queue's hold is released by the watchdog or the link is placed.
		readonly Dictionary<uint, string> heldItems = new();

		// The law switch rows are written once the planner's providers are resolved (they are found on the module's first tick, after the sink replays
		// the sources at WorldLoaded), or as "no_law" at the first state after the grace period when no law ever appears.
		bool lawRowsWritten;
		bool noLawRowsWritten;

		readonly struct PendingOrder
		{
			public readonly string Item;
			public readonly ImmutableArray<string> Variants;
			public readonly CPos Cell;
			public readonly int Tick;
			public readonly int Link;

			public PendingOrder(string item, ImmutableArray<string> variants, CPos cell, int tick, int link)
			{
				Item = item;
				Variants = variants;
				Cell = cell;
				Tick = tick;
				Link = link;
			}
		}

		public CrawlDecisionLog(BaseBuilderBotModuleCA baseBuilder, World world, Player player, CameoLogHub hub)
			: this(baseBuilder, hub, () => Array.IndexOf(world.Players, player), player)
		{
		}

		// Test seam: the seat resolver replaces the world lookup, and the live hooks never touch baseBuilder (only DescribeSwitches / DescribeState do).
		public CrawlDecisionLog(BaseBuilderBotModuleCA baseBuilder, CameoLogHub hub, Func<int> seatOf, Player owner = null)
		{
			this.baseBuilder = baseBuilder;
			this.hub = hub;
			this.seatOf = seatOf;

			// The hub keeps every source and replays it when the host installs the sink (a no-op source list in release).
			hub?.RegisterDecisionSource(this, owner);
		}

		public string ModuleId => Module;

		/// <summary>True only while the decision sink is installed and enabled. Every hook tests it first; the poll's call site also tests it so the delegate is not built while off.</summary>
		public bool Active => hub?.Decisions.Enabled == true;

		// The player's index in world.Players, the index the header seat record writes; resolved on first use (players exist by then).
		int Seat
		{
			get
			{
				if (seat == -2)
					seat = seatOf();

				return seat;
			}
		}

		// ---- pure line builders (no state, no world access): the record shapes, pinned by CrawlDecisionLogTest ----

		/// <summary>Ticks since the previous crawl pick, -1 before the first one.</summary>
		public static int SinceLastPick(int lastPickTick, int tick) => lastPickTick < 0 ? -1 : tick - lastPickTick;

		/// <summary>The crawl search counters of one visit, or searched=false when the single-candidate search ran (the row is off).</summary>
		public static BotDecisionLine AppendSearch(BotDecisionLine line, BaseBuilderQueueEvalCA.CrawlSearchStats stats)
		{
			line.Bool("searched", stats != null);
			if (stats == null)
				return line;

			line
				.Str("outcome", stats.Outcome.ToString())
				.Int("scanned", stats.Scanned)
				.Int("budget", BaseBuilderQueueEvalCA.CrawlSearchBudget)
				.Int("legal", stats.Legal)
				.Int("not_forward", stats.NonAdvancing)
				.Int("refused_place", stats.RejectedPlace)
				.Int("refused_far", stats.RejectedFar)
				.Int("refused_gap", stats.RejectedGap);

			// CRAWL FULL COMMIT S1-b (C6): the refused cells by cause, only when the DEV split ran for this search.
			return CrawlRefusedCause.Append(line, stats);
		}

		public static BotDecisionLine PickLine(int seat, int tick, string item, CPos cell, CPos aim, int link, int sinceLastPick,
			BaseBuilderQueueEvalCA.CrawlSearchStats stats)
		{
			return AppendSearch(BotDecisionLine.Begin("decision", tick, Module)
				.Int("seat", seat)
				.Str("decision", "crawl_pick")
				.Str("reason", stats == null ? "single_candidate" : "forward_cell_found")
				.Str("item", item)
				.Int("link", link)
				.Int("cx", cell.X)
				.Int("cy", cell.Y)
				.Int("aim_x", aim.X)
				.Int("aim_y", aim.Y)
				.Int("since_last_pick", sinceLastPick), stats);
		}

		public static BotDecisionLine SearchYieldLine(int seat, int tick, string item, CPos aim, int nextIndex, int blocked, int pendingRevalidation,
			BaseBuilderQueueEvalCA.CrawlSearchStats stats)
		{
			return AppendSearch(BotDecisionLine.Begin("decision", tick, Module)
				.Int("seat", seat)
				.Str("decision", "crawl_search_yield")
				.Str("reason", stats.Outcome.ToString())
				.Str("item", item)
				.Int("aim_x", aim.X)
				.Int("aim_y", aim.Y)
				.Int("next_index", nextIndex)
				.Int("blocked", blocked)
				.Int("pending_revalidation", pendingRevalidation)
				.Bool("parked", false), stats);
		}

		public static BotDecisionLine NoForwardLine(int seat, int tick, string item, CPos aim, CPos frontier, CPos? best,
			BaseBuilderQueueEvalCA.CrawlSearchStats stats, ExhaustedExtras? why = null, int frontierAge = -1, bool? afterProbe = null)
		{
			var line = BotDecisionLine.Begin("decision", tick, Module)
				.Int("seat", seat)
				.Str("decision", "crawl_no_forward_cell")
				.Str("reason", stats == null ? "no_forward_cell" : stats.Outcome.ToString())
				.Str("item", item)
				.Int("aim_x", aim.X)
				.Int("aim_y", aim.Y)
				.Int("frontier_x", frontier.X)
				.Int("frontier_y", frontier.Y)
				.Bool("has_best", best.HasValue)
				.Bool("placed_at_base_cell", true);

			if (best.HasValue)
				line.Int("best_x", best.Value.X).Int("best_y", best.Value.Y);

			line = AppendSearch(line, stats);

			// CRAWL-FIX-E X6: with row crawl_exhausted_keep_cash on, whether the pre-start probe saw this (item, aim) before the paid link reached placement (a fallback_after_probe). Row off = no field.
			if (afterProbe.HasValue)
				line.Bool("after_probe", afterProbe.Value);

			return why.HasValue ? AppendExhaustedWhy(line, stats, why.Value, frontierAge) : line;
		}

		/// <summary>
		/// CRAWL-FIX-E X6 (row crawl_exhausted_keep_cash): the pre-start probe of the crawl link and what the lane did with it. <paramref name="choice"/> = start / keep_cash / start_no_alternative,
		/// <paramref name="pick"/> = the item that started on that sweep ("" = none), <paramref name="probeAge"/> = ticks since the verdict was searched. Pure, for the tests.
		/// </summary>
		public static BotDecisionLine LinkProbeLine(int seat, int tick, string item, CPos aim, string verdict, int scanned, string choice, string pick, int probeAge,
			int cellsScanned = -1, long baseCellUs = -1)
		{
			// Crawl R1: cells_scanned / base_cell_us = K1's last base-cell walk step for this item (-1 = no walk ran).
			return BotDecisionLine.Begin("decision", tick, Module)
				.Int("seat", seat)
				.Str("decision", "crawl_link_probe")
				.Str("reason", verdict)
				.Str("item", item)
				.Int("aim_x", aim.X)
				.Int("aim_y", aim.Y)
				.Str("verdict", verdict)
				.Int("scanned", scanned)
				.Str("choice", choice)
				.Str("rescue_pick", pick ?? "")
				.Int("probe_age", probeAge)
				.Int("cells_scanned", cellsScanned)
				.Long("base_cell_us", baseCellUs);
		}

		/// <summary>X6: a probe row is written on a change of (item, verdict, choice, pick) and at most every <see cref="LinkWaitRepeatTicks"/> for the same one. Pure, for the tests.</summary>
		public static bool LinkProbeDue(string lastKey, int lastTick, string key, int tick) =>
			key != lastKey || tick - lastTick >= LinkWaitRepeatTicks;

		/// <summary>
		/// CRAWL-FIX-E X4 (crawl_search_exhausted_why): the DEV-only extras of an exhausted verdict, computed by the queue manager once per verdict and only while this log is active:
		/// the footprint size of the link and the cheapest other crawl-link type whose footprint would have been legal and forward at the first refused or first legal cell ("" = none).
		/// </summary>
		public readonly struct ExhaustedExtras
		{
			public readonly int LinkTiles;
			public readonly string AltLink;

			public ExhaustedExtras(int linkTiles, string altLink)
			{
				LinkTiles = linkTiles;
				AltLink = altLink ?? "";
			}
		}

		/// <summary>X4: the name of the gap rule that refused the search's candidates (a fixed table: the crawl search has one gap rule, the own-building buffer). Pure, for the tests.</summary>
		public static string GapRule(int rejectedGap) => rejectedGap > 0 ? "own_building_gap" : "none";

		/// <summary>X4: ticks since the frontier anchor last moved (-1 = never seen). Pure, for the tests.</summary>
		public static int FrontierAge(int movedTick, int tick) => movedTick < 0 ? -1 : tick - movedTick;

		/// <summary>
		/// X4: the why-fields of an exhausted verdict: the placement refusals split by cause (actor, terrain or resource, not adjacent to buildable area, other), the gap rule, the link footprint,
		/// the alternative link and the frontier age. Pure, for the tests.
		/// </summary>
		public static BotDecisionLine AppendExhaustedWhy(BotDecisionLine line, BaseBuilderQueueEvalCA.CrawlSearchStats stats, ExhaustedExtras why, int frontierAge)
		{
			return line
				.Int("place_actor", stats?.PlaceActor ?? 0)
				.Int("place_terrain", stats?.PlaceTerrain ?? 0)
				.Int("place_area", stats?.PlaceArea ?? 0)
				.Int("place_other", stats?.PlaceOther ?? 0)
				.Str("gap_rule", GapRule(stats?.RejectedGap ?? 0))
				.Int("gap_cells", stats?.GapCells ?? 0)
				.Int("link_tiles", why.LinkTiles)
				.Str("alt_link", why.AltLink)
				.Int("frontier_age", frontierAge);
		}

		public static BotDecisionLine HoldLine(int seat, int tick, string item, string state)
		{
			return BotDecisionLine.Begin("decision", tick, Module)
				.Int("seat", seat)
				.Str("decision", "crawl_hold")
				.Str("reason", state == "released_by_watchdog" ? "ready_watchdog_expired" : "no_crawl_aim")
				.Str("state", state)
				.Str("item", item);
		}

		public static BotDecisionLine ClaimRefusedLine(int seat, int tick, string item, int refusals)
		{
			return BotDecisionLine.Begin("decision", tick, Module)
				.Int("seat", seat)
				.Str("decision", "crawl_link_claim_refused")
				.Str("reason", "link_claimed_by_another_queue")
				.Str("item", item)
				.Int("refusals", refusals);
		}

		/// <summary>The same (outcome, chosen) pair is written again after this many ticks (the crawl_refused cadence).</summary>
		public const int LinkWaitRepeatTicks = 600;

		/// <summary>
		/// CRAWL-FIX-C6 slice 0: why the published crawl link was not the building lane's pick at this sweep. First match wins: the link itself was picked
		/// (started); the type is already in production (the planner skips a want while its type is in production); the MCV prerequisite took the lane;
		/// the front defence took it; some other item took it (the row names the stage); nothing was started at all. Pure, for the tests.
		/// </summary>
		public static string LinkWaitOutcome(string wanted, bool inProduction, string chosen, string mcvPrerequisite, string frontDefence)
		{
			if (chosen != null && chosen == wanted)
				return "started";

			if (inProduction)
				return "in_production";

			if (chosen == null)
				return "nothing_started";

			if (mcvPrerequisite != null && chosen == mcvPrerequisite)
				return "lane_taken_by_mcv_prerequisite";

			if (frontDefence != null && chosen == frontDefence)
				return "lane_taken_by_front_defence";

			return "lane_taken_by_other";
		}

		/// <summary>A (outcome, chosen) pair is written on change, and again after <see cref="LinkWaitRepeatTicks"/> unchanged. Pure, for the tests.</summary>
		public static bool LinkWaitDue(string lastOutcome, string lastChosen, int lastTick, string outcome, string chosen, int tick) =>
			outcome != lastOutcome || chosen != lastChosen || tick - lastTick >= LinkWaitRepeatTicks;

		/// <summary>The outcome label while a crawl goal exists but the planner has not published the link (the TF-1 progress barrier, Fable N1): every lane decision then still gets a row.</summary>
		public const string LinkUnpublished = "link_unpublished";

		/// <summary>The unpublished outcome: the lane picked the link type itself = an ordinary start (no row); anything else, or nothing, = link_unpublished. Pure, for the tests.</summary>
		public static string LinkWaitOutcomeUnpublished(string lastLink, string chosen) =>
			chosen != null && chosen == lastLink ? null : LinkUnpublished;

		public static BotDecisionLine LinkWaitLine(int seat, int tick, string item, string outcome, int age, string chosen, string chosenStage,
			int bank, int linkCost, int sinceLastPick)
		{
			return BotDecisionLine.Begin("decision", tick, Module)
				.Int("seat", seat)
				.Str("decision", "crawl_link_wait")
				.Str("reason", outcome)
				.Str("item", item)
				.Int("age", age)
				.Str("chosen", chosen)
				.Str("chosen_stage", chosenStage)
				.Int("bank", bank)
				.Int("link_cost", linkCost)
				.Int("since_last_pick", sinceLastPick);
		}

		public static BotDecisionLine OrderLine(int seat, int tick, string item, CPos cell, int link)
		{
			return BotDecisionLine.Begin("order", tick, Module)
				.Int("seat", seat)
				.Str("order", "crawl_place")
				.Str("item", item)
				.Int("link", link)
				.Int("cx", cell.X)
				.Int("cy", cell.Y);
		}

		public static BotDecisionLine OutcomeLine(int seat, int tick, string item, CPos cell, int link, bool accepted, int ticksAfterOrder)
		{
			return BotDecisionLine.Begin("outcome", tick, Module)
				.Int("seat", seat)
				.Str("order", "crawl_place")
				.Str("result", accepted ? "accepted" : "refused")
				.Str("reason", accepted ? "building_stands_on_cell" : "no_building_after_timeout")
				.Str("item", item)
				.Int("link", link)
				.Int("cx", cell.X)
				.Int("cy", cell.Y)
				.Int("ticks_after_order", ticksAfterOrder);
		}

		// ---- the live hooks (each returns at once when the sink is off) ----

		/// <summary>A crawl placement picked a cell: the decision record. Its link id ties the order and outcome that follow.</summary>
		public void Picked(string item, CPos cell, CPos aim, BaseBuilderQueueEvalCA.CrawlSearchStats stats, int tick)
		{
			if (!Active)
				return;

			picks++;
			var link = picks;
			linkWaitSince = -1; // a link started: the next wait is a new one
			hub.Decisions.Commit(PickLine(Seat, tick, item, cell, aim, link, SinceLastPick(lastPickTick, tick), stats));
			lastPickTick = tick;
			lastPickLink = link;
			lastPickCell = cell;
		}

		/// <summary>The bounded search spent its visit budget (or hit cells that may lift) without a verdict: no park, the building stays queued.</summary>
		public void SearchYield(string item, CPos aim, BaseBuilderQueueEvalCA.CrawlSearchStats stats, int blocked, int pendingRevalidation, int tick)
		{
			if (!Active || stats == null)
				return;

			yields++;
			hub.Decisions.Commit(SearchYieldLine(Seat, tick, item, aim, stats.NextIndex, blocked, pendingRevalidation, stats));
		}

		/// <summary>
		/// No forward cell: the link is placed at a base cell and the planner parks the target. <paramref name="why"/> = the DEV-only X4 extras (null = the row as before);
		/// <paramref name="afterProbe"/> = the X6 after_probe field (null = row off, no field).
		/// </summary>
		public void NoForwardCell(string item, CPos aim, CPos frontier, CPos? best, BaseBuilderQueueEvalCA.CrawlSearchStats stats, int tick, ExhaustedExtras? why = null, bool? afterProbe = null)
		{
			if (!Active)
				return;

			noForward++;
			NoteFrontier(frontier, tick);
			hub.Decisions.Commit(NoForwardLine(Seat, tick, item, aim, frontier, best, stats, why, FrontierAge(frontierMovedTick, tick), afterProbe));
		}

		// X6 crawl_link_probe: the last row's key and tick (log data only).
		string linkProbeLastKey;
		int linkProbeLastTick = int.MinValue / 2;

		/// <summary>X6: one probe row (see <see cref="LinkProbeLine"/>), deduplicated by <see cref="LinkProbeDue"/>. The caller is DEV-only.</summary>
		public void LinkProbe(string item, CPos aim, string verdict, int scanned, string choice, string pick, int probeAge, int tick, int cellsScanned = -1, long baseCellUs = -1)
		{
			if (!Active)
				return;

			var key = item + "|" + verdict + "|" + choice + "|" + pick;
			if (!LinkProbeDue(linkProbeLastKey, linkProbeLastTick, key, tick))
				return;

			linkProbeLastKey = key;
			linkProbeLastTick = tick;
			hub.Decisions.Commit(LinkProbeLine(Seat, tick, item, aim, verdict, scanned, choice, pick, probeAge, cellsScanned, baseCellUs));
		}

		// X4 frontier_age: the last frontier anchor this log saw (the planner's published anchor at each state, the search anchor at a verdict) and the tick it last moved. Log data only.
		CPos? frontierSeen;
		int frontierMovedTick = -1;

		void NoteFrontier(CPos? frontier, int tick)
		{
			if (!frontier.HasValue || frontierSeen == frontier)
				return;

			frontierSeen = frontier;
			frontierMovedTick = tick;
		}

		/// <summary>The link item of the last published want this log saw (null before the first), so an unpublished decision can name it.</summary>
		public string LastLinkItem => linkItemSeen;

		/// <summary>
		/// CRAWL-FIX-C6 slice 0: one empty-lane decision while the planner's crawl link is published and this lane can build it. Observation only: the planner
		/// already chose; nothing here changes an order, draws a random number or reads anything the decision did not. Written on change of (outcome, chosen)
		/// and every 600 ticks of the same pair; a wait that ends with the link started is closed by one "started" row (none when it started at first sight).
		/// <c>age</c> = ticks since the last link was picked (or since this log first saw the goal's link), so it INCLUDES the barrier gap while the planner has the link unpublished
		/// (the link_unpublished rows after a placed link, Fable review 1260c10c): a link_unpublished row at age 300 and a lane_taken_by_* row at age 700 belong to ONE wait.
		/// </summary>
		public void LinkWait(string wanted, string outcome, string chosen, string chosenStage, int bank, int linkCost, int tick)
		{
			if (!Active)
				return;

			linkItemSeen = wanted;
			if (linkWaitSince < 0 || linkWaitItem != wanted)
			{
				linkWaitSince = tick;
				linkWaitItem = wanted;
			}

			var age = tick - linkWaitSince;
			var started = outcome == "started";
			if (started && age == 0)
			{
				linkWaitSince = -1;
				return;
			}

			if (LinkWaitDue(linkWaitLastOutcome, linkWaitLastChosen, linkWaitLastTick, outcome, chosen, tick))
			{
				linkWaitLastOutcome = outcome;
				linkWaitLastChosen = chosen;
				linkWaitLastTick = tick;
				hub.Decisions.Commit(LinkWaitLine(Seat, tick, wanted, outcome, age, chosen, chosenStage, bank, linkCost, SinceLastPick(lastPickTick, tick)));
			}

			if (started)
				linkWaitSince = -1;
		}

		/// <summary>A READY crawl link is held for lack of an aim. Written once per held item and queue (any number of queues), not on every sweep.</summary>
		public void Hold(uint queueId, string item, int tick)
		{
			if (!Active)
				return;

			if (heldItems.TryGetValue(queueId, out var held) && held == item)
				return;

			heldItems[queueId] = item;
			holds++;
			hub.Decisions.Commit(HoldLine(Seat, tick, item, "held"));
		}

		/// <summary>The ready-watchdog released a held crawl link to a base cell.</summary>
		public void HoldReleased(uint queueId, string item, int tick)
		{
			if (!Active)
				return;

			heldItems.Remove(queueId);
			hub.Decisions.Commit(HoldLine(Seat, tick, item, "released_by_watchdog"));
		}

		/// <summary>A second queue was refused the planner's crawl link. Counted every time, written at most once per state period.</summary>
		public void ClaimRefused(string item, int tick)
		{
			if (!Active)
				return;

			claimRefusals++;
			if (tick - lastClaimLogTick < BotDecisionLogSchema.StatePeriodTicks)
				return;

			lastClaimLogTick = tick;
			hub.Decisions.Commit(ClaimRefusedLine(Seat, tick, item, claimRefusals));
		}

		/// <summary>
		/// The crawl placement order was issued: the order record (the queue's hold, if any, ended), and the engine's answer is polled by
		/// <see cref="PollOutcomes"/>. <paramref name="variants"/> are the placement variants of the item (the engine may stand a variant actor).
		/// </summary>
		public void Placed(uint queueId, string item, ImmutableArray<string> variants, CPos cell, int tick)
		{
			if (!Active)
				return;

			heldItems.Remove(queueId);
			var link = lastPickLink >= 0 && lastPickCell == cell ? lastPickLink : -1;
			pending.Add(new PendingOrder(item, variants, cell, tick, link));
			hub.Decisions.Commit(OrderLine(Seat, tick, item, cell, link));
		}

		/// <summary>True when an actor of this name is the ordered building: the item itself or one of its placement variants.</summary>
		public static bool IsOrderedBuilding(string actorName, string item, ImmutableArray<string> variants) =>
			actorName == item || (!variants.IsDefaultOrEmpty && variants.Contains(actorName));

		/// <summary>
		/// Resolve the pending orders: accepted once the ordered building (name or variant) stands on the cell, refused after the timeout.
		/// <paramref name="standsAt"/> takes the cell, the ordered item and its variants.
		/// </summary>
		public void PollOutcomes(int tick, Func<CPos, string, ImmutableArray<string>, bool> standsAt)
		{
			if (!Active || pending.Count == 0)
				return;

			for (var i = pending.Count - 1; i >= 0; i--)
			{
				var p = pending[i];
				if (standsAt(p.Cell, p.Item, p.Variants))
				{
					accepted++;
					hub.Decisions.Commit(OutcomeLine(Seat, tick, p.Item, p.Cell, p.Link, true, tick - p.Tick));
					pending.RemoveAt(i);
				}
				else if (tick - p.Tick > OutcomeTimeoutTicks)
				{
					refused++;
					hub.Decisions.Commit(OutcomeLine(Seat, tick, p.Item, p.Cell, p.Link, false, tick - p.Tick));
					pending.RemoveAt(i);
				}
			}
		}

		// ---- IBotDecisionSource ----

		public void DescribeSwitches(IBotDecisionSink sink, int tick)
		{
			if (!sink.Enabled)
				return;

			var info = baseBuilder.Info;
			WriteSwitch(sink, tick, "BaseCrawlChance", info.BaseCrawlChance.ToString(System.Globalization.CultureInfo.InvariantCulture));
			WriteSwitch(sink, tick, "BaseCrawlRadius", info.BaseCrawlRadius.ToString(System.Globalization.CultureInfo.InvariantCulture));
			WriteSwitch(sink, tick, "BaseCrawlCostThreshold", info.BaseCrawlCostThreshold.ToString(System.Globalization.CultureInfo.InvariantCulture));

			WriteLawSwitches(sink, tick);
		}

		// The law rows read the planner's providers, which the module resolves on its first tick, after the sink replays the sources at WorldLoaded.
		// They are written as soon as a law provider is there (this call, or the next state), and as "no_law" only when none appeared by the first state
		// after the grace period; a law that appears later writes its real rows after that.
		void WriteLawSwitches(IBotDecisionSink sink, int tick)
		{
			if (lawRowsWritten)
				return;

			var law = baseBuilder.RefineryLawProvider();
			if (law == null)
			{
				if (noLawRowsWritten || tick < BotDecisionLogSchema.StatePeriodTicks)
					return;

				noLawRowsWritten = true;
				WriteSwitch(sink, tick, "CrawlAdvanceOnly", "no_law");
				WriteSwitch(sink, tick, "CrawlAdvanceSearch", "no_law");
				WriteSwitch(sink, tick, "CrawlAllyAnchor", "no_law");
				WriteSwitch(sink, tick, "CrawlSearchBoundTicks", "no_law");
				return;
			}

			lawRowsWritten = true;
			WriteSwitch(sink, tick, "CrawlAdvanceOnly", law.CrawlAdvanceOnly ? "on" : "off");
			WriteSwitch(sink, tick, "CrawlAdvanceSearch", law.CrawlAdvanceSearch ? "on" : "off");
			WriteSwitch(sink, tick, "CrawlAllyAnchor", law.CrawlAllyAnchor ? "on" : "off");
			WriteSwitch(sink, tick, "CrawlSearchBoundTicks", law.CrawlSearchBoundTicks.ToString(System.Globalization.CultureInfo.InvariantCulture));
		}

		public void DescribeState(IBotDecisionSink sink, int tick)
		{
			if (!sink.Enabled)
				return;

			WriteLawSwitches(sink, tick);

			var law = baseBuilder.RefineryLawProvider();
			var target = baseBuilder.ExpansionTarget();
			var edge = law?.CrawlTargetEdge;
			var frontier = law?.CrawlFrontierAnchor;
			NoteFrontier(frontier, tick);

			var line = BotDecisionLine.Begin("state", tick, Module)
				.Int("seat", Seat)
				.Bool("module_enabled", !baseBuilder.IsTraitDisabled)
				.Bool("law_present", law != null)
				.Str("wanted_link", law?.WantedLinkBuilding)
				.Bool("has_target", target.HasValue)
				.Bool("has_aim_edge", edge.HasValue)
				.Bool("has_frontier", frontier.HasValue)
				.Int("picks", picks)
				.Int("search_yields", yields)
				.Int("no_forward_cells", noForward)
				.Int("holds", holds)
				.Int("link_claims_refused", claimRefusals)
				.Int("orders_accepted", accepted)
				.Int("orders_refused", refused)
				.Int("orders_pending", pending.Count)
				.Int("last_pick_tick", lastPickTick)
				.Int("ticks_since_pick", SinceLastPick(lastPickTick, tick));

			if (target.HasValue)
				line.Int("target_x", target.Value.X).Int("target_y", target.Value.Y);

			if (edge.HasValue)
				line.Int("aim_x", edge.Value.X).Int("aim_y", edge.Value.Y);

			if (frontier.HasValue)
				line.Int("frontier_x", frontier.Value.X).Int("frontier_y", frontier.Value.Y);

			sink.Commit(line);
		}

		void WriteSwitch(IBotDecisionSink sink, int tick, string name, string value)
		{
			sink.Commit(BotDecisionLine.Begin("switch", tick, Module)
				.Int("seat", Seat)
				.Str("name", name)
				.Str("value", value));
		}
	}
}
