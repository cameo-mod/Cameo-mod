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
using System.Linq;
using System.Runtime.CompilerServices;
using OpenRA.Mods.CA;
using OpenRA.Mods.Common.Traits;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// REFSCAN D-5 (design _12 3be85dba + ERRATUM_01 9c33a59b + IMPL_DOC_NOTES_01 ac106581; TREATMENT arm only):
	/// the site-first anytime refinery search. One episode per law refinery item in a building queue: it
	/// searches while the item is in production under a per-visit unit cap, keeps the K best legal sites and
	/// reserves the best one (mask + anchor), and at READY places from the bot module tick — live recheck,
	/// next-best, then the deadline phase — so nothing on the READY-to-placed path waits on WaitTicks, a park,
	/// the force or a relist. Synced bot code: integer ticks and units, ActorID / (d2, X, Y) / score orders and
	/// one keyed RNG stream with counted draws. Owned by <see cref="BaseBuilderBotModuleCA"/>, pumped from its
	/// BotTick before the queue managers run. Inert (no episode, empty mask) unless the law provider publishes
	/// <see cref="RefinerySiteSearchSettings.Enabled"/>.
	/// </summary>
	public sealed class RefinerySiteSearch
	{
		// Units of one O-3 or R chunk inside the O-3 : R phase (1 : 1, D-3).
		const int ChunkUnits = 16;

		// Units the O-3 : R phase runs before the O-1 + O-2 pass restarts (anchors and claims are re-peeked).
		const int O3RPhaseVisits = 4;

		// Before READY a full K-list only revalidates; the stream runs at most once per this many ticks. This build
		// has no STAGGER, so a visit is every tick (V = 1) and the D-3 units were sized for one visit per N ticks.
		const int FullListSearchIntervalTicks = 25;

		// One integer allowance across all producers. Preserve the normal prefetch grant.
		// A ready queue can borrow at most one more grant, never a fresh budget after TryPlace.
		internal struct PumpBudget
		{
			internal int Left;
			internal bool ClaimsStarted;
			bool atomicPoll;

			internal PumpBudget(int normal, int deadline, bool ready)
			{
				Left = ready ? (int)Math.Min(deadline, 2L * normal) : normal;
				ClaimsStarted = atomicPoll = false;
			}

			internal int Share(int remaining, int limit) =>
				Left == 0 ? 0 : Math.Min(limit, 1 + (Left - 1) / remaining);

			internal void Settle(int grant, int unused) => Left -= grant - unused;

			internal bool AllowPoll(bool atomic)
			{
				if (!atomic)
					return true;
				if (atomicPoll)
					return false;

				atomicPoll = true;
				return true;
			}
		}

		// Dilation by one and by two. Zone zero is tested first, so overlap is immaterial.
		// A min-heap has exactly the old (distance squared, X, Y) order without a bulk sort.
		internal sealed class AnchorWork
		{
			internal readonly System.Collections.Generic.PriorityQueue<CPos, (int, int, int)> Cells = new();
			internal readonly HashSet<CPos> Inner = new();
			internal readonly HashSet<CPos> Outer = new();
			IEnumerator<CPos> tiles;
			IEnumerator<CPos> resources;
			CPos center;

			internal void Reset()
			{
				tiles?.Dispose();
				resources?.Dispose();
				tiles = resources = null;
				Cells.Clear();
				Inner.Clear();
				Outer.Clear();
			}

			internal bool Resume(bool current)
			{
				if (!current)
					Reset();

				return current;
			}

			internal void Begin(CPos anchor, IEnumerable<CPos> annulus, IReadOnlyCollection<CPos> field)
			{
				Reset();
				center = anchor;
				tiles = annulus.GetEnumerator();
				resources = field?.GetEnumerator();
			}

			internal bool Preparing => tiles != null || resources != null;

			internal void Step()
			{
				for (var i = 0; i < ChunkUnits; i++)
				{
					if (tiles != null)
					{
						if (tiles.MoveNext())
						{
							var t = tiles.Current;
							Cells.Enqueue(t, ((t - center).LengthSquared, t.X, t.Y));
							continue;
						}

						tiles.Dispose();
						tiles = null;
					}

					if (resources == null)
						return;
					if (!resources.MoveNext())
					{
						resources.Dispose();
						resources = null;
						return;
					}

					var c = resources.Current;
					for (var dy = -2; dy <= 2; dy++)
						for (var dx = -2; dx <= 2; dx++)
						{
							var cell = new CPos(c.X + dx, c.Y + dy);
							if (Math.Abs(dx) <= 1 && Math.Abs(dy) <= 1)
								Inner.Add(cell);
							else
								Outer.Add(cell);
						}
				}
			}
		}

		internal static bool BetterForPlacement(bool relaxed, int rank, bool bestRelaxed, int bestRank) =>
			relaxed == bestRelaxed ? rank < bestRank : !relaxed;


		sealed class Candidate
		{
			public CPos Cell;
			public RefinerySiteScore Ranked;
			public RefinerySiteScore Score;
			public RefineryAnchorClaim? Claim;
			public int FoundTick;

			// REF-DEMAND-01: the site is legal only at the fallback spacing (its zone's full-spacing pass found none).
			public bool SpacingFallback;
		}

#if CAMEO_DEV_LOGGING
		// Counts include repeated candidate checks and revalidation, not unique cells.
		internal sealed class RejectionCounts
		{
			int footprint, range, dock, reserved;

			public void Count(BaseBuilderQueueEvalCA.SiteVerdict verdict)
			{
				switch (verdict)
				{
					case BaseBuilderQueueEvalCA.SiteVerdict.Footprint: footprint++; break;
					case BaseBuilderQueueEvalCA.SiteVerdict.Range: range++; break;
					case BaseBuilderQueueEvalCA.SiteVerdict.Dock: dock++; break;
					case BaseBuilderQueueEvalCA.SiteVerdict.Reserved: reserved++; break;
				}
			}

			public BotDecisionLine Append(BotDecisionLine line) => line.Int("reject_footprint", footprint)
				.Int("reject_range", range).Int("reject_dock", dock).Int("reject_reserved", reserved);
		}
#endif

		sealed class Episode
		{
			public long Key;
			public Actor Producer;
			public ProductionQueue Queue;
			public ProductionItem Item;
			public string ItemName;
			public ActorInfo ActorInfo;
			public BuildingInfo Bi;
			CVec[] offsets;

			public void FillFootprint(List<CPos> cells, CPos origin)
			{
				offsets ??= Bi.Tiles(origin).Select(t => t - origin).ToArray();
				cells.Clear();
				foreach (var offset in offsets)
					cells.Add(origin + offset);
			}
			public List<WVec> DockOffsets;
			public int OpenTick;
			public RefineryAnchorClaim? FirstService;
			public bool FirstServicePassDone;

			public readonly List<Candidate> Best = new();
			public int Rotate;
			public CPos? MaskCell;
			public CPos? HeldAnchor;

			// Candidate stream state.
			public bool InO3R;
			public int O3RUnits;
			public bool NextChunkIsO3 = true;
			public List<RefineryAnchorClaim> Anchors;
			public int AnchorIndex;
			public readonly List<RefineryAnchorClaim> ClaimBuffer = new();
			public readonly AnchorWork Work = new();
			public bool StartedAnchor;
			public int ChunkLeft = ChunkUnits;
			public int CheckedAt = -1;
			public bool FallbackExhausted;

			// REF-DEMAND-01: sites legal only at the fallback spacing wait here, never in Best, until the strict (full spacing) search has finished
			// with no site; StrictDone is set at that point and cleared when the next pass starts.
			public readonly List<Candidate> Relaxed = new();
			public bool StrictDone;

			// READY timeline (sec 4).
			public int? ReadyTick;
#if CAMEO_DEV_LOGGING
			public int NextHoldLogTick;
			public readonly RejectionCounts SiteRejections = new();
#endif
			public int? ReadyPrime;
			public CPos? LastPreferred;
			public bool DemandHold;
			public bool HandoffDone;
			public CPos? HandoffBest0;
			public Candidate Outstanding;
			public int OrderTick;
			public RefineryPlacedVia OutstandingVia;
			public bool OutstandingAfterVLast;
			public int Rejections;
			public bool HeldAtVLast;
			public int? VLast;
			public bool McvOverlap;
			public int? FirstFind;
			public int HoldWindow;
			public int? GapOrderBy;
			public readonly Dictionary<CPos, int> LastIllegal = new();

			public int Units;
			public long Draws;
			public BotCooldown FullListSearchCooldown;
		}

		readonly BaseBuilderBotModuleCA baseBuilder;
		readonly World world;
		readonly Player player;
		readonly IResourceLayer resourceLayer;
		readonly RefineryReservationMask mask = new();
		readonly List<Episode> episodes = new();
		readonly List<Episode> visiting = new();
		readonly List<Candidate> checking = new();
		readonly List<CPos> docks = new();
		readonly List<CPos> footprint = new();
		PumpBudget budget;
		int firstEpisode;
		readonly Dictionary<ProductionItem, Episode> byItem = new();
		readonly ConditionalWeakTable<ProductionItem, object> released = new();
		readonly Dictionary<CPos, long> anchorHeldBy = new();
		readonly HashSet<CPos> watched = new();
		readonly HashSet<CPos> dirty = new();
		readonly List<(CPos Center, int Reach)> providers = new();
		int providersTick = -1;
		(uint, string) providersFor;
		long nextKey;
		bool wired;
		bool watchStale;
		MersenneTwister rng;

		// REF-DEMAND-01: the law of the running Pump — the spacing source of every legality check made in it.
		IBotExpansionTargetProvider pumpLaw;

		// REF-SITELESS-01: the learned knobs of this player (the hold window), read once; and the need-field-reach expiry tick after a release with no
		// legal cell (-1 = not wanted). A candidate or a placed order clears it.
		IBotLearnedKnobs siteKnobs;
		int fieldReachUntil = -1;

		public RefinerySiteSearch(BaseBuilderBotModuleCA baseBuilder, World world, Player player, IResourceLayer resourceLayer)
		{
			this.baseBuilder = baseBuilder;
			this.world = world;
			this.player = player;
			this.resourceLayer = resourceLayer;
		}

		// SITE-RELEASE-01: the learned age describes a prolonged hold. Only the existing whole-domain certificate can authorize a no-site cancel.
		// The window is ref.siteless_hold_ticks in the registry, prior 250.
		public const string SitelessHoldKnob = "ref.siteless_hold_ticks";
		public const int SitelessHoldPrior = 250, MinSitelessHold = 60, MaxSitelessHold = 2000;

		int SitelessHoldWindow()
		{
			siteKnobs ??= player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
			return RefineryLearn.Resolve(siteKnobs, SitelessHoldKnob, SitelessHoldPrior, MinSitelessHold, MaxSitelessHold);
		}

		/// <summary>REF-SITELESS-01: true after a release with no legal cell, until the tick the release set (one learned window). The crawl planner reads it
		/// (CRAWL-REACH: reach the valuable fields); a candidate or a placed order clears it early.</summary>
		public bool NeedsFieldReach => world.WorldTick < fieldReachUntil;

		/// <summary>Open episodes (tests and DEV records).</summary>
		public int OpenEpisodes => episodes.Count;

		/// <summary>True iff an open episode owns this queue item — the queue sweep must not place it.</summary>
		public bool Owns(ProductionItem item) => item != null && byItem.ContainsKey(item);

		internal bool WasReleased(ProductionItem item) => released.TryGetValue(item, out _);
		internal void ClearFieldReach() => fieldReachUntil = -1;

		/// <summary>
		/// F2: the mask check for a placement that is not an episode's own (the queue sweep's emission point and
		/// the engine MCV deploy veto, D-6). True iff a footprint cell is reserved by any episode.
		/// </summary>
		public bool Masked(ActorInfo building, CPos topLeft)
		{
			if (mask.IsEmpty || building == null)
				return false;

			var bi = building.TraitInfoOrDefault<BuildingInfo>();
			return bi != null ? mask.Blocks(bi.Tiles(topLeft), RefineryReservationMask.None) : mask.Blocks(new[] { topLeft }, RefineryReservationMask.None);
		}

		public void Dispose()
		{
			if (!wired)
				return;

			foreach (var episode in episodes)
				episode.Work.Reset();

			world.ActorMap.CellUpdated -= CellChanged;
			world.Map.CustomTerrain.CellEntryChanged -= CellChanged;
			if (resourceLayer != null)
				resourceLayer.CellChanged -= ResourceChanged;

			wired = false;
		}

		void Wire()
		{
			if (wired)
				return;

			wired = true;
			world.ActorMap.CellUpdated += CellChanged;
			world.Map.CustomTerrain.CellEntryChanged += CellChanged;
			if (resourceLayer != null)
				resourceLayer.CellChanged += ResourceChanged;
		}

		// Sec 3.4: the per-cell watch over every K-list member's footprint marks it dirty, O(1) per event.
		void CellChanged(CPos cell)
		{
			if (watched.Contains(cell))
				dirty.Add(cell);
		}

		void ResourceChanged(CPos cell, string type) => CellChanged(cell);

		/// <summary>
		/// One bot visit (BaseBuilderBotModuleCA.BotTick, before the queue managers). With the law off or the
		/// search disabled every open episode ends LAW OFF and releases its reservation in this same tick.
		/// </summary>
		public void Pump(IBot bot, IBotExpansionTargetProvider law)
		{
			pumpLaw = law;
			var settings = law?.RefinerySiteSearch ?? default;
			if (law == null || !settings.Enabled)
			{
				for (var i = episodes.Count - 1; i >= 0; i--)
					End(episodes[i], RefineryEpisodeEnd.LawOff);

				dirty.Clear();
				return;
			}

			Wire();
			rng ??= BotRng.For(player, "RefinerySiteSearch");
			var now = world.WorldTick;
			BindNewItems(law, now);

			visiting.Clear();
			var ready = false;
			foreach (var episode in episodes)
			{
				visiting.Add(episode);
				ready |= episode.Item.Done;
			}

			budget = new PumpBudget(settings.SearchVisitUnits, settings.DeadlineVisitUnits, ready);
			if (firstEpisode >= visiting.Count)
				firstEpisode = 0;

			// Even without a search share, observe death, handoff, order timeout and Ready expiry.
			for (var i = 0; i < visiting.Count; i++)
			{
				var e = visiting[(firstEpisode + i) % visiting.Count];
				var grant = budget.Share(visiting.Count - i, e.Item.Done ? settings.DeadlineVisitUnits : settings.SearchVisitUnits);
				// Charge visit setup, including binding and header checks. With a
				// single credit, bundle setup with one step so even tiny grants progress.
				var left = grant > 1 ? grant - 1 : grant;
				Visit(bot, law, settings, e, now, ref left);
				budget.Settle(grant, left);
			}

			if (visiting.Count > 1)
				firstEpisode = (firstEpisode + 1) % visiting.Count;
			visiting.Clear();

			dirty.Clear();
			if (watchStale)
			{
				watched.Clear();
				foreach (var e in episodes)
					foreach (var c in e.Best)
						foreach (var t in e.Bi.Tiles(c.Cell))
							watched.Add(t);

				watchStale = false;
			}
		}

		// REFINERY-YARD-01 (F-B1): the expansion yard a queued refinery is for. On a shared queue that is the bound yard served next;
		// otherwise the producer itself. The handoff checks key on this yard, not on the building whose queue holds the item.
		static uint ServedYardOf(IBotExpansionTargetProvider law, uint producerId) => law.RefineryHandoffYard(producerId, out _);

		// Sec 2 / 2.1: an episode opens when a refinery item is first seen in a building queue (queue order =
		// admission order, so binding is FIFO per producer and name), keyed by a per-player sequence. Each
		// episode binds one item instance by reference; its end follows that instance. After a load every
		// queued refinery opens a fresh episode the same way (nothing is saved).
		void BindNewItems(IBotExpansionTargetProvider law, int now)
		{
			// The planner's crawl link and front defence are not refinery placements (the queue sweep classes them
			// BaseCrawl / Defense before the refinery test), so a same-named want is never an episode.
			var link = law.WantedLinkBuilding;
			var front = law.WantedFrontDefence;
			foreach (var category in baseBuilder.Info.BuildingQueues.OrderBy(c => c, StringComparer.Ordinal))
			{
				foreach (var queue in AIUtils.FindQueues(player, category))
				{
					foreach (var item in queue.AllQueued())
					{
						if (!baseBuilder.Info.RefineryTypes.Contains(item.Item) || byItem.ContainsKey(item) || baseBuilder.RefPlacementMarkLive(item)
							|| released.TryGetValue(item, out _)
							|| law.RefineryHandoffField(ServedYardOf(law, queue.Actor.ActorID)).HasValue
							|| item.Item == link || item.Item == front)
							continue;

						if (!world.Map.Rules.Actors.TryGetValue(item.Item, out var ai) || ai.TraitInfoOrDefault<BuildingInfo>() is not { } bi)
							continue;

						var e = new Episode
						{
							Key = nextKey++,
							Producer = queue.Actor,
							Queue = queue,
							Item = item,
							ItemName = item.Item,
							ActorInfo = ai,
							Bi = bi,
							DockOffsets = ai.TraitInfos<DockHostInfo>().Select(d => d.DockOffset).DefaultIfEmpty(WVec.Zero).ToList(),
							OpenTick = now,
							FirstService = baseBuilder.FirstServiceFor(item),
						};

						episodes.Add(e);
						byItem[item] = e;
						Dev(e, now, "open", "");
					}
				}
			}
		}

		void Visit(IBot bot, IBotExpansionTargetProvider law, RefinerySiteSearchSettings settings, Episode e, int now, ref int units)
		{
			if (e.Producer.IsDead || !e.Producer.IsInWorld || e.Producer.Owner != player)
			{
				End(e, RefineryEpisodeEnd.ProducerLost);
				return;
			}

			if (!e.Queue.AllQueued().Any(i => ReferenceEquals(i, e.Item)))
			{
				// The item left its queue: an accepted PlaceBuilding removes it (Placed); a cancel removes it
				// without one of our orders in flight (Cancelled).
				End(e, e.Outstanding != null ? RefineryEpisodeEnd.Placed : RefineryEpisodeEnd.Cancelled);
				return;
			}

			// REF-SITELESS-01: a candidate ends the need for field reach. The release itself is checked after the search step, below.
			if (e.Best.Count > 0)
				fieldReachUntil = -1;

			// Once an observed MCV-to-yard binding exists, the normal queue path owns the first
			// refinery so it can enforce the exact leased field and its bounded retry policy.
			// A still-in-flight site-search order is allowed to resolve before yielding ownership.
			if (law.RefineryHandoffField(ServedYardOf(law, e.Producer.ActorID)).HasValue && e.Outstanding == null)
			{
				End(e, RefineryEpisodeEnd.Handoff);
				return;
			}

			// Sec 4.1 / D-1 (a): t_R is the Done flip; a demand-bound item's clock runs from max(t_R, deploy).
			if (e.Item.Done && e.ReadyTick == null)
			{
				e.ReadyTick = now;
				Dev(e, now, "done", "");
			}

			var demand = baseBuilder.ExpansionPrebuildEnabled ? baseBuilder.DemandForQueuedItem(e.ItemName, e.Producer) : null;
			if (e.ReadyTick != null && e.ReadyPrime == null)
			{
				if (demand != null && !demand.Deployed)
					e.DemandHold = true;
				else
				{
					e.ReadyPrime = now;
					e.HoldWindow = SitelessHoldWindow();
					if (MiddleSiteOn && baseBuilder.ManagerFor(e.Queue.Info.Type)?.SharesReadyClock(e.Item) == true)
						e.GapOrderBy = RefineryGapDeadlineCA.OrderBy(now, settings.OrderLatencyTicks);
					Dev(e, now, "ready", $"tR={e.ReadyTick} hold={(e.DemandHold ? 1 : 0)}");
					ExpirePrefetchedRelaxed(e, now);
					if (e.FirstService.HasValue)
					{
						if (e.FirstServicePassDone && e.Best.Count == 0)
							RestartFirstServicePass(e);
					}
				}
			}

			var ready = e.ReadyPrime != null;
			var handoffVisit = ready && !e.HandoffDone;
			if (handoffVisit)
				e.HandoffBest0 = e.Best.Count > 0 ? e.Best[0].Cell : null;

			e.FallbackExhausted = false;
			if (units > (ready ? RefinerySiteSearchLogic.K : 1))
				Revalidate(law, e, now, ref units);

			if (!ready)
			{
				e.LastPreferred = PreferredAnchor(law, demand);
				if (units > 0 && (e.Best.Count < RefinerySiteSearchLogic.K || e.FullListSearchCooldown.Ready(now)))
				{
					e.FullListSearchCooldown.Start(now, FullListSearchIntervalTicks);
					Search(law, settings, e, demand, now, ref units, false);
				}

				LogHold(e, now, "await_deployment");

				UpdateMask(e);
				return;
			}

			var latency = MiddleSiteOrderLatency(settings);
			if (e.Outstanding != null && RefinerySiteSearchLogic.OrderOverdue(now, e.OrderTick, latency))
			{
				// Sec 4.2 step 3: still queued (Done) after t_order + L_o*, so the order was rejected at application.
				e.Rejections++;
				e.Best.Remove(e.Outstanding);
				Dev(e, now, "reject", $"cell={e.Outstanding.Cell} reason=order_unresolved_after_latency");
				e.Outstanding = null;
				watchStale = true;
			}

			if (e.Outstanding == null && law.RefineryHandoffField(ServedYardOf(law, e.Producer.ActorID)).HasValue)
			{
				End(e, RefineryEpisodeEnd.Handoff);
				return;
			}

			// Sec 4.2 step 4: the duplicate guard — no re-issue before t_order + L_o*.
			if (e.Outstanding == null)
			{
				RefreshFirstService(law, e, demand, now);
				if (!e.FirstService.HasValue && !MiddleSiteHold(law, e, demand, now) && ReleaseIfDue(e, now, false))
					return;

				// A crawl can reach a field before or after READY. Refresh only on
				// transitions so a stable target cannot keep restarting a paged scan.
				var preferred = e.FirstService?.Anchor ?? PreferredAnchor(law, demand);
				var cached = e.Best.Count == 0 ? null : e.Best[0].Claim?.Anchor;
				if (RefinerySiteSearchLogic.RefreshForAnchor(preferred, cached, e.LastPreferred, handoffVisit))
				{
					e.Best.Clear();
					e.Relaxed.Clear();
					e.InO3R = false;
					e.Anchors = null;
					e.StrictDone = false;
					UpdateMask(e);
					watchStale = true;
				}

				e.LastPreferred = preferred;
				if (!TryPlace(bot, law, settings, e, demand, now, handoffVisit ? null : RefineryPlacedVia.DeadlinePhase, ref units))
				{
					// Keep live dispatch checks inside this share. Never wait for a better score.
					var reserve = Math.Min(RefinerySiteSearchLogic.K, units / 2);
					units -= reserve;
					Search(law, settings, e, demand, now, ref units, true);
					units += reserve;
					if (!TryPlace(bot, law, settings, e, demand, now, RefineryPlacedVia.DeadlinePhase, ref units)
						&& !e.FirstService.HasValue && !MiddleSiteHold(law, e, demand, now)
						&& ReleaseIfDue(e, now, e.FallbackExhausted && e.Best.Count == 0,
							e.Best.Count == 0 && demand == null && baseBuilder.RequestedRefineries.Count == 0))
						return;
				}
			}

			e.HandoffDone = true;

			LogHold(e, now, e.FallbackExhausted ? "fallback_exhausted" : "search_pending");

			// Sec 4.3 / E-2: v_last is the last visit with v + L_o* <= t_R' + 75, from the real visit schedule;
			// "held a reserved site at v_last" = an order outstanding when that visit ends.
			if (RefinerySiteSearchLogic.IsOrderingVisit(now, e.ReadyPrime.Value, latency))
			{
				e.VLast = now;
				e.HeldAtVLast = e.Outstanding != null;
			}

			UpdateMask(e);
		}

		const int MiddleSiteOrderFloor = 40;
		AblationLatch ablateRefMiddleSite;

		bool MiddleSiteOn => baseBuilder.Info.RefMiddleSite01
			&& !ablateRefMiddleSite.Off(player, AblationIds.RefMiddleSite01);

		int MiddleSiteReadyDeadline(Episode e) =>
			MiddleSiteOn ? Math.Min(e.HoldWindow, RefinerySiteSearchLogic.DeadlineTicks) : e.HoldWindow;

		int MiddleSiteOrderLatency(RefinerySiteSearchSettings settings) =>
			MiddleSiteOn ? Math.Max(MiddleSiteOrderFloor, settings.OrderLatencyTicks) : settings.OrderLatencyTicks;

		bool MiddleSiteHold(IBotExpansionTargetProvider law, Episode e, ExpansionDemand demand, int now) =>
			MiddleSiteOn && !e.FirstService.HasValue && demand == null && baseBuilder.RequestedRefineries.Count == 0
			&& law.ExpansionTarget.HasValue && now - e.ReadyPrime.Value < Math.Min(e.HoldWindow, MiddleSiteOrderFloor)
			&& AIUtils.CountActorByCommonName(baseBuilder.RefineryBuildings) > 0;

		// Sec 4.2 step 1: live recheck of the K-list in order; the first legal member is ordered this visit.
		bool TryPlace(IBot bot, IBotExpansionTargetProvider law, RefinerySiteSearchSettings settings, Episode e,
			ExpansionDemand demand, int now, RefineryPlacedVia? via, ref int units)
		{
			var qm = baseBuilder.ManagerFor(e.Queue.Info.Type);
			if (qm == null || MiddleSiteHold(law, e, demand, now))
				return false;

			while (units > 0 && e.Best.Count > 0)
			{
				units--;
				// Strict before relaxed, then service rank, then the original stable list order.
				var c = e.Best[0];
				var rank = qm.ServiceRank(e.ActorInfo, e.Bi, c.Cell);
				for (var i = 1; i < e.Best.Count; i++)
				{
					var other = e.Best[i];
					var next = qm.ServiceRank(e.ActorInfo, e.Bi, other.Cell);
					if (!BetterForPlacement(other.SpacingFallback, next, c.SpacingFallback, rank))
						continue;

					c = other;
					rank = next;
				}

				e.Units++;
				if (!LegalFor(e, c))
				{
					Drop(e, c, now);
					continue;
				}

				// A prefetched site may still be buildable after its nearby field
				// disappears. Let the ordered scan decide whether to reuse it as
				// a distant fallback instead of spending the old near-field rank.
				if (c.Claim is { } claim
					? !law.RefineryClaimCurrent(claim)
					: RefinerySiteSearchLogic.NeedsGapCheck(c.Score, c.FoundTick, now)
						&& !RefinerySiteSearchLogic.AdmitSample(law.RefineryResourceGap(e.ItemName, c.Cell)))
				{
					Dev(e, now, "lost_nearby_field", $"cell={c.Cell} old_gap={c.Score.Gap}");
					e.Best.Remove(c);
					watchStale = true;
					continue;
				}

				// G-REF-2 defect (3): the placed-via is decided before the emission so the episode's REF-1 row carries the same label as the order.
				var placedVia = via ?? (e.HandoffBest0 == c.Cell ? RefineryPlacedVia.ReservedHit : RefineryPlacedVia.NextBest);
				qm.EmitEpisodePlacement(bot, e.Queue, e.Item, c.Cell, c.Claim, demand, placedVia);
				e.Outstanding = c;
				fieldReachUntil = -1; // REF-SITELESS-01: a placed order ends the need for field reach
				e.OrderTick = now;
				e.OutstandingVia = placedVia;
				e.OutstandingAfterVLast = !RefinerySiteSearchLogic.IsOrderingVisit(now, e.ReadyPrime.Value, MiddleSiteOrderLatency(settings));
				e.LastIllegal.TryGetValue(c.Cell, out var tlo);
				Dev(e, now, "order", $"cell={c.Cell} score={c.Score} vfind={c.FoundTick} tlo={(tlo > 0 ? tlo : e.OpenTick)} "
					+ $"via={e.OutstandingVia} late={(e.OutstandingAfterVLast ? 1 : 0)}");
				return true;
			}

			return false;
		}

		// Sec 3.4 / N-b: Best[0], then dirty members, then one rotated member — each one unit.
		void Revalidate(IBotExpansionTargetProvider law, Episode e, int now, ref int units)
		{
			if (units == 0 || e.Best.Count == 0)
				return;

			var check = checking;
			check.Clear();
			check.Add(e.Best[0]);
			if (dirty.Count > 0)
				for (var i = 1; i < e.Best.Count; i++)
					if (e.Bi.Tiles(e.Best[i].Cell).Any(dirty.Contains))
						check.Add(e.Best[i]);

			if (e.Best.Count > 1)
			{
				var r = e.Best[1 + (e.Rotate++ % (e.Best.Count - 1))];
				if (!check.Contains(r))
					check.Add(r);
			}

			foreach (var c in check)
			{
				if (units <= 0)
					break;

				if (ReferenceEquals(c, e.Outstanding))
					continue;

				units--;
				e.Units++;
				if (!LegalFor(e, c))
					Drop(e, c, now);
			}

			check.Clear();
		}

		void Drop(Episode e, Candidate c, int now)
		{
			// Sec 8 / T-15b: a reserved site lost to an own construction yard is the mcv-overlap cross-check.
			if (e.Best.Count > 0 && ReferenceEquals(e.Best[0], c))
				foreach (var t in e.Bi.Tiles(c.Cell))
					foreach (var a in world.ActorMap.GetActorsAt(t))
						if (a.Owner == player && baseBuilder.Info.ConstructionYardTypes.Contains(a.Info.Name))
							e.McvOverlap = true;

			e.LastIllegal[c.Cell] = now;
			e.Best.Remove(c);
			watchStale = true;
		}

		// Sec 3.1 / 3.4: LegalFor(e, c) = Legal(c) && !MaskBlocks(c, footprint, e), and a class-0 site's anchor is
		// not the reserved anchor of another episode.
		bool LegalFor(Episode e, Candidate c)
		{
			if (c.Claim is { } claim && anchorHeldBy.TryGetValue(claim.Anchor, out var holder) && holder != e.Key)
				return false;

			return LegalCell(e, c.Cell) && SpacingAdmits(c.Cell, c.SpacingFallback);
		}

		// REF-DEMAND-01 (row ref_demand): the site's friendly-spacing tier; always allowed with the spacing off (no law, classic, switch off).
		int SpacingTier(CPos cell) =>
			pumpLaw != null && pumpLaw.RefinerySpacingActive ? pumpLaw.RefinerySiteSpacingTier(cell) : RefineryDemand.SpacingAllowed;

		bool SpacingAdmits(CPos cell, bool fallback)
		{
			var tier = SpacingTier(cell);
			return tier == RefineryDemand.SpacingAllowed || (fallback && tier == RefineryDemand.SpacingFallbackOnly);
		}

		bool LegalCell(Episode e, CPos cell)
		{
			if (!world.Map.Contains(cell))
				return false;

			var verdict = BaseBuilderQueueEvalCA.CheckRefinerySite(world, player, resourceLayer, e.ActorInfo, e.Bi, e.Producer, true,
				e.DockOffsets, baseBuilder.ResourceMapModule?.Info.ValuableResourceTypes, cell);

			// Check both footprint and dock against reservations from other episodes.
			if (verdict == BaseBuilderQueueEvalCA.SiteVerdict.Legal && !mask.IsEmpty)
			{
				e.FillFootprint(footprint, cell);
				if (mask.BlocksSite(footprint, DockCells(e, cell), e.Key))
					verdict = BaseBuilderQueueEvalCA.SiteVerdict.Reserved;
			}

#if CAMEO_DEV_LOGGING
			e.SiteRejections.Count(verdict);
#endif
			return verdict == BaseBuilderQueueEvalCA.SiteVerdict.Legal;
		}

		// The dock cells of a site at this top-left cell: the same cells UpdateMask reserves and LegalCell checks.
		List<CPos> DockCells(Episode e, CPos cell)
		{
			var cells = docks;
			cells.Clear();
			foreach (var off in e.DockOffsets)
				cells.Add(world.Map.CellContaining(world.Map.CenterOfCell(cell) + e.Bi.CenterOffset(world) + off));

			return cells;
		}

		void Offer(Episode e, CPos cell, RefinerySiteScore score, RefineryAnchorClaim? claim, int now, bool spacingFallback = false)
		{
			// A distant fallback belongs to the released search. It must not outrank a serving site.
			var manager = baseBuilder.ManagerFor(e.Queue.Info.Type);
			if (manager?.RanksCrawl(e.ItemName) == true && score.Class == 1 && !RefinerySiteSearchLogic.AdmitSample(score.Gap))
				return;

			var c = new Candidate { Cell = cell, Score = score, Claim = claim, FoundTick = now, SpacingFallback = spacingFallback };
			var rank = manager?.ServiceRank(e.ActorInfo, e.Bi, cell) ?? 0;
			c.Ranked = new RefinerySiteScore(CrawlPlacementOrder.SiteOrder(spacingFallback, rank, score.Class), score.Tier, score.Gap, score.D2, score.X, score.Y);
			if (!spacingFallback)
				EvictRelaxedForStrict(e, cell, now);

			if (spacingFallback)
			{
				// Deferred: a relaxed site never enters Best before the strict search is exhausted (PromoteRelaxed).
				RefinerySiteSearchLogic.InsertBest(e.Relaxed, c, x => x.Ranked, x => x.Cell);
				return;
			}

			if (RefinerySiteSearchLogic.InsertBest(e.Best, c, x => x.Ranked, x => x.Cell) < 0)
				return;

			e.FirstFind ??= now;
			watchStale = true;
		}

		// REF-PREFETCH-FRESH (row ref_prefetch_fresh): a relaxed site promoted into Best before READY lives on a certificate that may be stale when the
		// building is done. At the READY flip every such member is dropped and the candidate stream restarts its pass (the same step the pass end takes), so
		// a relaxed site is only used again after a certificate drawn from the current board (PromoteRelaxed). Strict members and an issued order stay.
		void ExpirePrefetchedRelaxed(Episode e, int now)
		{
			if (!baseBuilder.RefPrefetchFreshArmed)
				return;

			var expired = RefinerySiteSearchLogic.TakeRelaxed(e.Best, x => x.SpacingFallback, x => ReferenceEquals(x, e.Outstanding));
			if (expired.Count == 0)
				return;

			e.InO3R = false;
			e.Anchors = null;
			watchStale = true;
			Dev(e, now, "relaxed_expired", $"n={expired.Count} first={expired[0].Cell}");
		}

		// REF-PREFETCH-FRESH: a strict offer outranks every relaxed one, whatever the score classes say (a relaxed claim site is class 0, a strict widened site class 1).
		// The relaxed members leave Best and wait in Relaxed again; they come back through PromoteRelaxed only when no strict site stands.
		void EvictRelaxedForStrict(Episode e, CPos cell, int now)
		{
			if (!baseBuilder.RefPrefetchFreshArmed || e.Best.Count == 0)
				return;

			var evicted = RefinerySiteSearchLogic.TakeRelaxed(e.Best, x => x.SpacingFallback, x => ReferenceEquals(x, e.Outstanding));
			if (evicted.Count == 0)
				return;

			foreach (var r in evicted)
				RefinerySiteSearchLogic.InsertBest(e.Relaxed, r, x => x.Ranked, x => x.Cell);

			watchStale = true;
			Dev(e, now, "relaxed_outranked", $"n={evicted.Count} strict={cell}");
		}

		// REF-DEMAND-01: the exhaustive strict certificate arrived (the paged scan drained its whole domain; random samples and the visit budget never count). With no strict site the legal relaxed ones enter Best now; with a strict site they are dropped.
		void PromoteRelaxed(Episode e, int now)
		{
			e.StrictDone = true;
			if (RefineryDemand.RelaxedGate(true, e.Best.Count, e.Relaxed.Count) == RefineryDemand.RelaxedStep.Promote)
				foreach (var c in e.Relaxed)
					if (LegalFor(e, c) && RefinerySiteSearchLogic.InsertBest(e.Best, c, x => x.Ranked, x => x.Cell) >= 0)
					{
						e.FirstFind ??= now;
						watchStale = true;
					}

			e.Relaxed.Clear();
		}

		// Sec 3.3: the cyclic candidate stream — the O-1 + O-2 pass (anchors re-peeked at pass start, each
		// annulus in (d2, X, Y) order), then O-3 : R at 1 : 1 for a bounded number of visits, then again.
		void Search(IBotExpansionTargetProvider law, RefinerySiteSearchSettings settings, Episode e, ExpansionDemand demand,
			int now, ref int units, bool deadline)
		{
			if (e.FirstServicePassDone)
				return;

			// Every iteration charges a unit or moves the stream to a charging step; the guard is a backstop only.
			var guard = 0;
			while (units > 0 && guard++ < 65536)
			{
				if (!e.InO3R)
				{
					if (e.Anchors == null && budget.ClaimsStarted)
						return;
#if CAMEO_DEV_LOGGING
					using var timing = new PumpTiming(baseBuilder.BbSpikeActive, 0);
#endif
					if (!StepClaims(law, e, demand, now, ref units))
					{
						if (e.FirstService.HasValue)
						{
							PromoteRelaxed(e, now);
							e.FirstServicePassDone = true;
							return;
						}

						e.InO3R = true;
						e.O3RUnits = 0;
					}

					continue;
				}

				if (e.O3RUnits >= O3RPhaseVisits * settings.SearchVisitUnits && e.ChunkLeft == ChunkUnits)
				{
					e.InO3R = false;
					e.Anchors = null;
					continue;
				}

				// Keep partial O-3 / sample chunks in the same order over a yield.
				int chunk;
				if (e.NextChunkIsO3)
				{
#if CAMEO_DEV_LOGGING
					using var timing = new PumpTiming(baseBuilder.BbSpikeActive, 1);
#endif
					var atomic = law.RefineryPollIsAtomic(e.Producer, e.ItemName);
					if (!budget.AllowPoll(atomic))
						return;

					var checks = Math.Min(units - 1, 1 + e.Relaxed.Count);
					chunk = Math.Min(e.ChunkLeft, Math.Min(units - checks, settings.OrderBuildUnits));
					// One poll includes its site recheck and at most K relaxed validations.
					// The terminal coherence pass must finish in this tick. Debit the rest
					// of this share for it and never admit a second such poll in this Pump.
					units = atomic ? 0 : units - chunk - checks;
					StepFallback(law, settings, e, now, chunk, deadline);
				}
				else
				{
#if CAMEO_DEV_LOGGING
					using var timing = new PumpTiming(baseBuilder.BbSpikeActive, 2);
#endif
					// Each sample includes a legal check and possible gap/rank work.
					// Snapshot setup is charged on the first batch for this producer.
					if (units > 1 && (providersTick != now || providersFor != (e.Producer.ActorID, e.ItemName)))
						units--;

					chunk = Math.Min(e.ChunkLeft, Math.Max(1, units / 2));
					units -= units == 1 ? 1 : 2 * chunk;
					StepSamples(law, e, now, chunk);
				}

				e.ChunkLeft -= chunk;
				if (e.ChunkLeft == 0)
				{
					e.NextChunkIsO3 = !e.NextChunkIsO3;
					e.ChunkLeft = ChunkUnits;
				}

				e.Units += chunk;
				e.O3RUnits += chunk;
				if (deadline && e.FallbackExhausted)
					return;
			}
		}

		void RefreshFirstService(IBotExpansionTargetProvider law, Episode e, ExpansionDemand demand, int now)
		{
			if (!baseBuilder.RefFirstServiceArmed || demand?.ReservedClaim != null || baseBuilder.RequestedRefineries.Count != 0)
			{
				if (e.FirstService.HasValue)
				{
					e.FirstService = null;
					baseBuilder.ForgetFirstService(e.Item);
					RestartFirstServicePass(e);
				}

				return;
			}

			if (e.FirstService is { } claim)
			{
				var noSite = e.FirstServicePassDone && e.Best.Count == 0;
				var timeout = (long)now - e.ReadyPrime.Value >= MiddleSiteReadyDeadline(e);
				if (!noSite && !timeout && law.FirstServiceCurrent(claim))
					return;

				if (noSite || timeout)
					law.FirstServiceDefer(claim, noSite ? FirstServiceReleaseReason.NoSite : FirstServiceReleaseReason.ReadyDeadline);

				baseBuilder.ForgetFirstService(e.Item);
			}

			RefineryAnchorClaim? next = null;
			if ((long)now - e.ReadyPrime.Value < MiddleSiteReadyDeadline(e))
			{
				var goal = MiddleSiteOn && law.ExpansionTarget.HasValue ? PreferredAnchor(law, demand) : null;
				if (goal.HasValue)
					next = baseBuilder.FirstServiceClaim(goal);
				if (!next.HasValue && !MiddleSiteHold(law, e, demand, now))
					next = baseBuilder.FirstServiceClaim();
			}
			if (!e.FirstService.HasValue && !next.HasValue)
				return;

			e.FirstService = next;
			if (next is { } nextClaim)
				baseBuilder.BindFirstService(e.Item, nextClaim);

			RestartFirstServicePass(e);
		}

		void RestartFirstServicePass(Episode e)
		{
			e.Best.Clear();
			e.Relaxed.Clear();
			e.Anchors = null;
			e.InO3R = false;
			e.StrictDone = false;
			e.FirstServicePassDone = false;
			UpdateMask(e);
			watchStale = true;
		}

		bool ReleaseIfDue(Episode e, int now, bool passComplete, bool missed = false)
		{
			var ticks = now - e.ReadyPrime.Value;
			var limit = RefineryGapDeadlineCA.PreferenceLimit(MiddleSiteReadyDeadline(e),
				e.GapOrderBy.HasValue && missed, MiddleSiteOrderFloor);
			if (!RefinerySiteSearchLogic.ReleaseToPlaceAnywhere(ticks, limit, passComplete))
				return false;

			released.Add(e.Item, new object());
			fieldReachUntil = now + e.HoldWindow;
			Dev(e, now, "refscan_release", $"ticks={ticks} passes={(passComplete ? 1 : 0)}");
			End(e, RefineryEpisodeEnd.Handoff);
			if (e.GapOrderBy is int orderBy)
				baseBuilder.ManagerFor(e.Queue.Info.Type)?.ResumeReleasedGap(e.Queue, e.Item, orderBy,
					e.ReadyPrime.Value + MiddleSiteReadyDeadline(e));
			return true;
		}

		CPos? PreferredAnchor(IBotExpansionTargetProvider law, ExpansionDemand demand)
		{
			if (demand?.ReservedClaim is { } reserved && law.RefineryAnchorReserved(reserved.Anchor, demand))
				return reserved.Anchor;

			return demand == null && baseBuilder.RequestedRefineries.Count == 0 && law.WantsRefineryAtExpansionTarget ? law.RefineryClaimTarget : null;
		}

		// O-1 + O-2: one charged step (an anchor's preparation, or one annulus cell). False = the pass is done.
		bool StepClaims(IBotExpansionTargetProvider law, Episode e, ExpansionDemand demand, int now, ref int units)
		{
			if (e.Anchors == null)
			{
				// O-1: the ECON-A R6 claim the demand reserved at admission (tier 0), then O-2 in the ladder's order.
				budget.ClaimsStarted = true;
				var setup = Math.Min(units, ChunkUnits);
				units -= setup;
				e.Units += setup;
				e.Anchors = e.ClaimBuffer;
				e.Anchors.Clear();
				e.Relaxed.Clear();
				e.StrictDone = false;
				CPos? o1 = null;
				if (demand?.ReservedClaim is { } reserved && law.RefineryAnchorReserved(reserved.Anchor, demand)
					&& law.RefineryClaimCurrent(reserved))
				{
					e.Anchors.Add(reserved);
					o1 = reserved.Anchor;
				}

				if (e.FirstService is { } first)
				{
					e.Anchors.Clear();
					e.Anchors.Add(first);
					e.AnchorIndex = 0;
					e.Work.Reset();
					e.StartedAnchor = false;
					return true;
				}

				var requestRef = demand?.Mcv ?? BaseBuilderQueueEvalCA.FirstRequestedRefinery(baseBuilder.RequestedRefineries);
				CPos? near = requestRef != null && baseBuilder.RequestedRefineries.TryGetValue(requestRef, out var request)
					? request.ConyardLoc : null;
				// Only promote a claim the planner still offers. An MCV reservation
				// or an explicit yard request always keeps its own priority.
				var priority = o1 == null && near == null ? PreferredAnchor(law, demand) : null;
				foreach (var claim in law.PeekRefineryClaims(near))
				{
					if (claim.Anchor == o1)
						continue;

					if (claim.Anchor == priority)
						e.Anchors.Insert(0, claim);
					else
						e.Anchors.Add(claim);
				}

				e.AnchorIndex = 0;
				e.Work.Reset();
				e.StartedAnchor = false;
				return e.Anchors.Count > 0;
			}

			if (e.AnchorIndex >= e.Anchors.Count)
				return false;

			var anchor = e.Anchors[e.AnchorIndex];
			if (!e.StartedAnchor || e.CheckedAt != now)
			{
				e.CheckedAt = now;
				if (!e.Work.Resume(law.RefineryClaimCurrent(anchor)))
				{
					// Skip this stale claim rather than resetting to the first anchor forever.
					// The next pass re-peeks. Other candidates and the Ready clock survive.
					e.AnchorIndex++;
					e.StartedAnchor = false;
					units--;
					e.Units++;
					return true;
				}
			}

			var tier = e.AnchorIndex;

			// A full K-list whose worst member beats any site this tier can give skips the rest of the pass.
			if (e.Best.Count >= RefinerySiteSearchLogic.K
				&& e.Best[^1].Ranked.CompareTo(new RefinerySiteScore(0, tier, 0, 0, int.MinValue, int.MinValue)) < 0)
			{
				e.AnchorIndex = e.Anchors.Count;
				return false;
			}

			var work = e.Work;
			if (!e.StartedAnchor)
			{
				work.Begin(anchor.Anchor, world.Map.FindTilesInAnnulus(anchor.Anchor, 0, law.ExpansionTargetClaimRadius), anchor.ResourceCells);
				e.StartedAnchor = true;
			}

			units--;
			e.Units++;
			if (work.Preparing)
			{
				work.Step();
				return true;
			}

			if (!work.Cells.TryDequeue(out var cell, out _))
			{
				e.AnchorIndex++;
				e.StartedAnchor = false;
				return true;
			}

			var d2 = (long)(cell - anchor.Anchor).LengthSquared;
			if (e.Best.Count >= RefinerySiteSearchLogic.K
				&& e.Best[^1].Ranked.CompareTo(new RefinerySiteScore(0, tier, 0, d2, int.MinValue, int.MinValue)) < 0)
			{
				// Annulus cells come in d2 order: nothing later on this anchor can enter the K-list.
				work.Cells.Clear();
				return true;
			}

			if (anchorHeldBy.TryGetValue(anchor.Anchor, out var holder) && holder != e.Key)
			{
				work.Cells.Clear();
				return true;
			}

			if (!LegalCell(e, cell))
			{
				e.LastIllegal[cell] = now;
				return true;
			}

			// REF-DEMAND-01: a cell within the spacing of a friendly refinery is refused; one legal only at the fallback spacing scores after
			// every full-spacing site of the same claim (gap + 2), so the zone retries at the fallback spacing only when the full one gives none.
			var spacingTier = SpacingTier(cell);
			if (spacingTier == RefineryDemand.SpacingRefused)
			{
				e.LastIllegal[cell] = now;
				return true;
			}

			// The law's gap rule (QM LawRefineryPlacement): gap 0 or 1 only; an anchor with no resource cells is
			// the plain nearest-placeable case and scores as gap 0.
			var gap = 0;
			if (work.Inner.Count != 0)
			{
				e.FillFootprint(footprint, cell);
				gap = BaseBuilderQueueEvalCA.FootprintGap(footprint, work.Inner, work.Outer);
				if (gap < 0 || gap > 1)
					return true;
			}

			var relaxed = spacingTier == RefineryDemand.SpacingFallbackOnly;
			Offer(e, cell, new RefinerySiteScore(0, tier, relaxed ? gap + 2 : gap, d2, cell.X, cell.Y), anchor, now, relaxed);
			return true;
		}

		// O-3: the widened scan's own paged (rank, X, Y) pass, one budgeted poll per chunk. Its Exhausted verdict
		// is the certificate the deadline phase may cancel on.
		void StepFallback(IBotExpansionTargetProvider law, RefinerySiteSearchSettings settings, Episode e, int now, int chunk, bool deadline)
		{
			var budget = Math.Min(chunk, settings.OrderBuildUnits);
			var outcome = law.PollRefineryFallbackSite(e.Producer, e.ItemName, true, budget, deadline, out var site);
			if (outcome == RefineryFallbackOutcome.Exhausted)
			{
				e.FallbackExhausted = true;

				// The exhaustive strict certificate: the paged scan walked its whole domain and found no legal cell at all.
				PromoteRelaxed(e, now);
			}

			if (outcome != RefineryFallbackOutcome.Site || site is not { } cell)
				return;

			// The scan hands out a fallback-spacing site only after its strict candidates are drained; it waits in Relaxed like every relaxed site.
			var tier = SpacingTier(cell);
			if (!LegalCell(e, cell) || tier == RefineryDemand.SpacingRefused)
			{
				e.LastIllegal[cell] = now;
				return;
			}

			var relaxedSite = tier == RefineryDemand.SpacingFallbackOnly;
			Offer(e, cell, new RefinerySiteScore(1, 0, law.RefineryResourceGap(e.ItemName, cell), 0, cell.X, cell.Y), null, now, relaxedSite);

			// The scan hands out a fallback-spacing cell only after every strict candidate of its domain is drained: that is the certificate.
			if (relaxedSite)
				PromoteRelaxed(e, now);
		}

		// R: seeded samples — a provider uniformly from the ActorID-ordered list, then a cell uniformly in its
		// reach square. Every draw is counted; the provider list is an S-class snapshot taken per chunk.
		void StepSamples(IBotExpansionTargetProvider law, Episode e, int now, int chunk)
		{
			// The provider snapshot is taken once per tick per (producer, item) and shared by every chunk.
			if (providersTick != now || providersFor != (e.Producer.ActorID, e.ItemName))
			{
				law.RefinerySearchProviders(e.Producer, e.ItemName, providers);
				providersTick = now;
				providersFor = (e.Producer.ActorID, e.ItemName);
			}

			if (providers.Count == 0)
				return;

			// N-1 (587A0D62): one sample per charged unit.
			for (var n = 0; n < chunk; n++)
			{
				var p = providers[rng.Next(providers.Count)];
				var cell = new CPos(p.Center.X + rng.Next(-p.Reach, p.Reach + 1), p.Center.Y + rng.Next(-p.Reach, p.Reach + 1));
				e.Draws += 3;
				if (!LegalCell(e, cell) || SpacingTier(cell) != RefineryDemand.SpacingAllowed)
				{
					e.LastIllegal[cell] = now;
					continue;
				}

				// Random provider samples have no field reservation. Leave wider sites
				// to the ordered fallback scan instead of accepting arbitrary base cells.
				var gap = law.RefineryResourceGap(e.ItemName, cell);
				if (RefinerySiteSearchLogic.AdmitSample(gap))
					Offer(e, cell, new RefinerySiteScore(1, 0, gap, 0, cell.X, cell.Y), null, now);
			}
		}

		// Sec 3.4: the mask covers the reserved site (the outstanding order's cell, else Best[0]) — its footprint
		// and dock cells — and its class-0 anchor is held against every other episode.
		void UpdateMask(Episode e)
		{
			var site = e.Outstanding ?? (e.Best.Count > 0 ? e.Best[0] : null);

			// A better score can replace the claim without moving the footprint.
			RefinerySiteSearchLogic.UpdateAnchor(anchorHeldBy, e.Key, ref e.HeldAnchor, site?.Claim?.Anchor);
			if (site?.Cell == e.MaskCell)
				return;

			if (site == null)
			{
				mask.Release(e.Key);
				e.MaskCell = null;
				return;
			}

			var cells = footprint;
			cells.Clear();
			cells.AddRange(e.Bi.Tiles(site.Cell));
			cells.AddRange(DockCells(e, site.Cell));

			mask.Set(e.Key, cells);
			e.MaskCell = site.Cell;
		}

		void End(Episode e, RefineryEpisodeEnd end)
		{
#if CAMEO_DEV_LOGGING
			var now = world.WorldTick;
			var facts = new RefineryEpisodeFacts
			{
				ReadyTick = e.ReadyPrime,
				EndTick = now,
				End = end,
				EverFound = e.FirstFind != null,
				OrderIssuedAfterVLast = e.OutstandingAfterVLast,
				HeldAtVLast = e.HeldAtVLast,
				Rejections = e.Rejections,
				McvOverlap = e.McvOverlap,
				Via = e.Outstanding != null ? e.OutstandingVia : RefineryPlacedVia.None,
			};

			var cls = RefinerySiteSearchLogic.Classify(facts);
			// A disappearing item does not itself prove placement or cancellation.
			var inferredEnd = end == RefineryEpisodeEnd.Placed || end == RefineryEpisodeEnd.Cancelled;
			Dev(e, now, "end", $"end={(inferredEnd ? "Unknown" : end.ToString())} cls={(inferredEnd ? "UNKNOWN" : cls)} tR={e.ReadyTick?.ToString() ?? "-"} tRp={e.ReadyPrime?.ToString() ?? "-"} "
				+ $"order={(e.Outstanding != null ? e.OrderTick.ToString() : "-")} placed=- "
				+ $"vlast={e.VLast?.ToString() ?? "-"} vfind={e.Outstanding?.FoundTick.ToString() ?? "-"} first={e.FirstFind?.ToString() ?? "-"} "
				+ $"hold={(e.DemandHold ? 1 : 0)} rej={e.Rejections} units={e.Units} draws={e.Draws}");
#endif

			mask.Release(e.Key);
			RefinerySiteSearchLogic.UpdateAnchor(anchorHeldBy, e.Key, ref e.HeldAnchor, null);

			e.Work.Reset();
			byItem.Remove(e.Item);
			episodes.Remove(e);
			watchStale = true;
		}

#if CAMEO_DEV_LOGGING
		readonly ref struct PumpTiming
		{
			readonly BbSpikeVisitProbe probe;
			readonly int phase;
			readonly long start;

			internal PumpTiming(BbSpikeVisitProbe probe, int phase)
			{
				this.probe = probe;
				this.phase = phase;
				start = probe == null ? 0 : DevCheckClock.Now();
			}

			public void Dispose() => probe?.AddPumpTicks(phase, DevCheckClock.Now() - start);
		}
#endif

#if CAMEO_DEV_LOGGING
		internal static bool TakeHoldSample(int now, int? readyTick, bool cancelled, bool outstanding, ref int nextTick)
		{
			if (cancelled || !readyTick.HasValue || outstanding || now < nextTick)
				return false;

			nextTick = now + 250;
			return true;
		}
#endif

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void LogHold(Episode e, int now, string reason)
		{
#if CAMEO_DEV_LOGGING
			if (TakeHoldSample(now, e.ReadyTick, false, e.Outstanding != null, ref e.NextHoldLogTick))
				Dev(e, now, reason, "");
#endif
		}

		// Sec 8: the per-event DEV record (DEV build only; the official build carries no dev logging).
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void Dev(Episode e, int now, string evt, string fields)
		{
#if CAMEO_DEV_LOGGING
			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink?.Enabled == true)
				sink.Commit(e.SiteRejections.Append(BotDecisionLine.Begin("decision", now, "base_builder")
					.Int("seat", Array.IndexOf(world.Players, player)).Str("topic", "refinery_search")
					.Str("queue", e.Queue.Info.Group ?? e.Queue.Info.Type)
					.Long("search_id", e.Key).Long("producer", e.Producer.ActorID).Str("item", e.ItemName)
					.Str("reason", evt).Int("ready_age", e.ReadyTick.HasValue ? now - e.ReadyTick.Value : -1)
					.Int("candidates", e.Best.Count).Int("relaxed", e.Relaxed.Count).Bool("strict_done", e.StrictDone)
					.Bool("fallback_exhausted", e.FallbackExhausted).Str("detail", fields)));

			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): REFSCAN ep={e.Key} {evt} item={e.ItemName} producer={e.Producer.ActorID} tick={now} {fields}");
#endif
		}
	}
}
