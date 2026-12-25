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
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public readonly record struct CrawlPlacementProof(int Tier, bool Advance, bool Known, int Delta, CPos? Goal,
		string Reason, string Source, int Issued, int ReadyTick = -1, string Phase = null,
		int Gap = int.MaxValue, string GapPhase = null);

	public static class CrawlPlacementOrder
	{
		// These are ordering keys, not thresholds. Keep the legal fallback even at a lost origin.
		public static int SaferService(int rank, bool recentLoss) => rank * 2 + (recentLoss ? 1 : 0);

		public static bool Deadline(bool armed, int now, int ready, int limit) =>
			armed && (long)now - ready >= limit;

		public static bool WaitForGain(bool requested, bool armed, bool deadline, int best) =>
			requested && armed && !deadline && best >= 2;

		public static bool ContinueRanking(bool deadline, bool found, bool complete, int visits, int limit, bool refinery, int best) =>
			!deadline && !found && !complete && !EndPreference(visits, limit, refinery, best);

		public static bool TakeRefinery(int score, int best, bool deadline) =>
			score < best && (deadline || score < 14);

		public static bool NeedsUnrestricted(bool refinery, bool finished, bool hasWinner) =>
			refinery && finished && !hasWinner;

		public static long Preference(int rank, int goalIndex, int distance, bool recentLoss, bool noAccess)
		{
			if (rank == 3)
				return long.MaxValue;

			return ((long)(noAccess ? 1 : 0) << 48) + ((long)rank << 40) +
				((long)(recentLoss ? 1 : 0) << 39) + ((long)goalIndex << 32) + distance;
		}

		public static bool Saturated(int before, int minimum) => before == int.MaxValue || before < minimum;

		public static CPos ForwardOrigin(CPos p, CPos goal, CVec dims, int turn)
		{
			var d = goal - p;
			var x = p.X - dims.X / 2;
			var y = p.Y - dims.Y / 2;
			if (Math.Abs(d.X) >= Math.Abs(d.Y))
			{
				x = d.X > 0 ? p.X + 1 : p.X - dims.X;
				y += turn * dims.Y;
			}
			else
			{
				y = d.Y > 0 ? p.Y + 1 : p.Y - dims.Y;
				x += turn * dims.X;
			}

			return new CPos(x, y);
		}

		// Primary, other goal, no progress, protected plan. Smaller wins.
		public static int Rank(bool planned, int current, int other, bool link = false, int minimum = 1) =>
			planned && !link ? 3 : current >= minimum ? 0 : other >= minimum ? 1 : 2;

		public static int SiteOrder(bool fallback, int rank, int gap) => (fallback ? 16 : 0) + rank * 2 + gap;

		public static bool PreferRefinery(int score, int best, int visits, int limit) =>
			score < best && (visits < limit || score / 4 < best / 4);

		public static int ReleasedOrder(bool serving, int spacing, int rank) =>
			serving ? spacing * 4 + rank : 12 + rank;

		public static bool EndPreference(int visits, int limit, bool refinery, int best) =>
			visits >= limit && (!refinery || best < 4);

		public static int CursorSlots(int grant, bool refinery) =>
			refinery ? (grant - 4) / 3 : grant - 4;

		public static int Tier(bool refinery, bool serves, int rank) =>
			refinery ? (serves ? (rank < 2 ? 1 : 2) : (rank < 2 ? 3 : 4)) : rank < 2 ? rank + 1 : 3;

		public static int Gain(CPos? goal, int before, int after) =>
			goal == null || before == int.MaxValue || after == int.MaxValue ? 0 : before - after;
	}

	partial class BaseBuilderQueueManagerCA
	{
		sealed class CrawlFrame
		{
			public readonly List<CPos> Goals = [];
			readonly List<int> distances = [];
			readonly List<CPos> edges = [];
			public CPos? Aim => Goals.Count == 0 ? null : Goals[0];
			public CPos? Lane;
			public int Minimum;
			public IReadOnlySet<CPos> Plan;

			public void Add(CPos? goal)
			{
				if (goal is not CPos cell || Goals.Contains(cell))
					return;

				Goals.Add(cell);
				distances.Add(int.MaxValue);
				edges.Add(default);
			}

			public void Include(CPos tile)
			{
				for (var i = 0; i < Goals.Count; i++)
				{
					var d = (tile - Goals[i]).LengthSquared;
					if (d >= distances[i])
						continue;

					distances[i] = d;
					edges[i] = tile;
				}
			}

			public void SkipCompleted()
			{
				for (var i = Goals.Count - 1; i >= 0; i--)
					if (CrawlPlacementOrder.Saturated(distances[i], Minimum))
					{
						Goals.RemoveAt(i);
						distances.RemoveAt(i);
						edges.RemoveAt(i);
					}
			}

			public int Distance(int goal) => distances[goal];

			// Try each goal before spending the grant walking a single provider rectangle.
			// Every origin, including duplicates, goes through the normal charged cursor.
			public void Lead(List<PlaceAnywhereCA.Rect> rects, CVec dims)
			{
				var probes = new List<PlaceAnywhereCA.Rect>();
				foreach (var turn in new[] { 0, -1, 1 })
					for (var i = 0; i < Goals.Count; i++)
					{
						var origin = CrawlPlacementOrder.ForwardOrigin(edges[i], Goals[i], dims, turn);
						probes.Add(new PlaceAnywhereCA.Rect(origin.X, origin.Y, 1, 1));
					}

				rects.InsertRange(0, probes);
			}

			public int Evaluate(BuildingInfo bi, CPos cell, out int delta, out CPos? goal, bool link = false)
			{
				delta = 0;
				goal = Aim;
				if (!link && BaseBuilderBotModuleCA.CrawlFootprintBlocked(Plan, bi, cell))
					return 3;

				for (var i = 0; i < Goals.Count; i++)
				{
					var nearest = int.MaxValue;
					foreach (var pair in bi.Footprint)
						if (pair.Value != FootprintCellType.Empty)
							nearest = Math.Min(nearest, (cell + pair.Key - Goals[i]).LengthSquared);

					var gain = CrawlPlacementOrder.Gain(Goals[i], distances[i], nearest);
					if (i == 0)
						delta = gain;
					if (gain < Minimum)
						continue;

					delta = gain;
					goal = Goals[i];
					return i == 0 ? 0 : 1;
				}

				return 2;
			}
		}

		CrawlFrame crawlFrame;
		int crawlFrameTick = -1;

		CrawlFrame CurrentCrawl()
		{
			if (crawlFrameTick == world.WorldTick)
				return crawlFrame;

			crawlFrameTick = world.WorldTick;
			crawlFrame = null;
			var law = baseBuilder.RefineryLawProvider();
			if (!PlaceAnywhere02On || law?.CrawlAdvanceOnly != true)
				return null;

			var frame = new CrawlFrame
			{
				Plan = law.CrawlPlannedFootprintCells,
				Minimum = RefineryLearn.Resolve(CrawlKnobs(), "bb.crawl_minimum_gain", 1, 1, 1024)
			};
			// The observed branch only. Never invoke the omniscient classic picker.
			var home = baseBuilder.CrawlHome;
			frame.Lane = ObservedCrawlLane(world.Map.CenterOfCell(home)) ?? law.FrontDefenceCell;

			// ZERG-CRAWL-GOAL-01: a bot that can only link with creep colonies spends each of them on its one goal.
			if (baseBuilder.CreepCrawlOn && law.CrawlColonyOnly)
			{
				var bounds = world.Map.Bounds;
				var front = frame.Lane ?? new MPos(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2).ToCPos(world.Map);
				foreach (var goal in CreepLinkCA.ColonyGoals(law.CrawlTargetEdge ?? law.CrawlCommittedGoal, law.CrawlNextFields.Select(f => f.Center).ToArray(), home, front))
					if (frame.Goals.Count < 3)
						frame.Add(goal);
			}
			else
			{
				frame.Add(law.CrawlTargetEdge);
				foreach (var field in law.CrawlNextFields)
					if (frame.Goals.Count < 3 && (field.Center != law.ExpansionTarget || law.CrawlTargetEdge == null))
						frame.Add(field.Center);
			}

			if (frame.Goals.Count == 0 && law.CrawlNextFields.Count == 0)
				frame.Add(law.ExpansionTarget ?? law.RefineryClaimTarget);

			frame.Add(frame.Lane);
			if (frame.Goals.Count == 0)
				return null;

			foreach (var a in world.ActorsHavingTrait<GivesBuildableArea>())
			{
				if (a.Owner != player && (!law.CrawlAllyAnchor || !a.CanBeViewedByPlayer(player)
					|| a.Owner.RelationshipWith(player) != PlayerRelationship.Ally
					|| a.TraitsImplementing<GivesBuildableArea>().All(g => g.Info.OnlyAllowPlacementFromSelf)))
					continue;

				if (a.IsDead || !a.IsInWorld)
					continue;

				if (a.Info.TraitInfoOrDefault<BuildingInfo>() is BuildingInfo bi)
				{
					foreach (var pair in bi.Footprint)
						if (pair.Value != FootprintCellType.Empty)
							frame.Include(a.Location + pair.Key);
				}
				else
					frame.Include(a.Location);
			}

			frame.SkipCompleted();
			return crawlFrame = frame.Goals.Count == 0 ? null : frame;
		}

		int lossMemoryTick = -1;
		int lossMemory, lossRadius;

		bool LostHere(CPos cell)
		{
			if (lossMemoryTick != world.WorldTick)
			{
				lossMemoryTick = world.WorldTick;
				lossMemory = RefineryLearn.Resolve(CrawlKnobs(), "bb.crawl_loss_memory", 750, 1, 65535);
				lossRadius = RefineryLearn.Resolve(CrawlKnobs(), "bb.crawl_loss_radius", 1, 0, 2);
			}

			for (var y = -lossRadius; y <= lossRadius; y++)
				for (var x = -lossRadius; x <= lossRadius; x++)
					if (baseBuilder.RecentCrawlLoss(cell + new CVec(x, y), lossMemory))
						return true;

			return false;
		}

		// Prefer a free approach for an actual own ground vehicle. No path search per origin.
		Mobile RepairVehicle()
		{
			foreach (var pair in world.ActorsWithTrait<Harvester>())
				if (pair.Actor.Owner == player && pair.Actor.IsInWorld && !pair.Actor.IsDead &&
					pair.Actor.TraitOrDefault<Mobile>() is Mobile mobile)
					return mobile;

			return null;
		}

		bool Approach(Mobile vehicle, CPos origin, CVec size)
		{
			bool Open(int x, int y)
			{
				var tile = origin + new CVec(x, y);
				return world.Map.Contains(tile) && (vehicle != null
					? vehicle.CanEnterCell(tile, check: BlockedByActor.Immovable)
					: !world.ActorMap.AnyActorsAt(tile));
			}

			return Open(size.X / 2, -1) || Open(size.X / 2, size.Y) ||
				Open(-1, size.Y / 2) || Open(size.X, size.Y / 2);
		}

		internal int ServiceRank(ActorInfo actor, BuildingInfo bi, CPos cell)
		{
			if (!RanksCrawl(actor.Name))
				return 0;

			var rank = CurrentCrawl()?.Evaluate(bi, cell, out _, out _) ?? 0;
			return CrawlPlacementOrder.SaferService(rank, LostHere(cell));
		}

		sealed class CrawlPass
		{
			public bool Done, WaitForGain, RankedWinner;
			public int BestService = int.MaxValue;
			public int Visits, Limit;
			public int Best = int.MaxValue;
			public CPos? Site;
			public bool Serving;
			public PlaceAnywhereCA.Rect[] Domain;
			public PlaceAnywhereCA.Cursor Cursor;
			public HashSet<CPos> Seen = new();
			public readonly CPos?[] Choices = new CPos?[3];
			public readonly long[] Merits = [long.MaxValue, long.MaxValue, long.MaxValue];
			public CPos? Preferred;
			public int Variant;
			public string Source;
			public CPos? FailedAim;
			public WVec[] Docks;

			// DEPOT-BEHIND-FRONT-01: set with the domain, for the service depot only.
			public DepotSetbackCA.Line? Setback;
			public IReadOnlySet<CPos> SetbackPlan;
		}

		readonly ConditionalWeakTable<ProductionItem, CrawlPass> crawlPasses = new();

		ActorInfo CrawlVariant(ActorInfo actor, int variant) => variant == 0 ? actor :
			world.Map.Rules.Actors[actor.TraitInfo<PlaceBuildingVariantsInfo>().Actors[variant - 1]];

		bool Serves(ActorInfo actor, BuildingInfo bi, Actor producer, CPos cell, WVec[] docks) =>
			baseBuilder.RefineryLawProvider() is { } law &&
			RefinerySiteSearchLogic.AdmitSample(law.RefineryResourceGap(actor.Name, cell)) &&
			BaseBuilderQueueEvalCA.RefinerySiteLegal(world, player, resourceLayer, actor, bi, producer, true,
				docks, baseBuilder.ResourceMapModule?.Info.ValuableResourceTypes, cell);

		// True means another bounded visit is needed. A spent cursor never resets on goal changes.
		bool RankReady(ProductionQueue queue, ProductionItem item, ActorInfo actor, bool refinery, bool baseCrawl,
			ref CPos? winner, ref int variant, ref string source, out bool ranked, bool holdRank = false)
		{
#if CAMEO_DEV_LOGGING
			using var jitFirstStep = BeginJitFirstStep();
#endif
			ranked = false;
			if ((!holdRank && !RanksCrawl(item.Item)) || actor.TraitInfoOrDefault<BuildingInfo>() is not BuildingInfo bi)
				return false;

			var link = baseCrawl || baseBuilder.RefineryLawProvider()?.WantedLinkBuilding == item.Item;
			var pass = holdRank ? new CrawlPass() : crawlPasses.GetValue(item, static _ => new CrawlPass());
			if (pass.Done)
				return false;

#if CAMEO_DEV_LOGGING
			using var bbStep = BbStepScope.Step(baseBuilder.BbSpikeActive, BbStep.Rank);
			placeStepStamp = BbPlaceStepStamp.Now();
			var start = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			var frame = CurrentCrawl();
			var depot = baseBuilder.IsRepairDepot(actor);
			// Expired spread returns before testing any cells. Give the hold one normal forward grant instead.
			var spread = !holdRank && frame != null && CrawlSpreadApplies(actor, refinery, depot);
			if (frame == null && !refinery && !depot && !pass.WaitForGain && (!winner.HasValue || !LostHere(winner.Value)) &&
				pass.Preferred == null && pass.Domain == null)
				return false;

			if (pass.Domain == null && winner.HasValue && !refinery)
			{
				pass.Preferred = winner;
				pass.Variant = variant;
				pass.Source = source;
				if (!depot && !spread && !LostHere(winner.Value) && frame != null &&
					CrawlVariant(actor, variant).TraitInfoOrDefault<BuildingInfo>() is { } preferred &&
					frame.Evaluate(preferred, winner.Value, out _, out _, link) == 0)
				{
					pass.Done = true;
					return false;
				}
			}

			if (DeferPlaceAnywhereStep(queue))
			{
				// Lane C cannot resume a demand-bound or over-limit classic pick. Never strand that winner.
				if (!refinery && winner.HasValue && !AnywhereStillOwned(queue,
					new PendingAnywhere { Item = item, ItemName = item.Item }))
				{
					pass.Done = true;
					return false;
				}

				return true;
			}

			NotePlaceAnywhereStep();
			var budget = CrawlGrant();
#if CAMEO_DEV_LOGGING
			placeAnywhereStepBudget = budget;
			placeAnywhereStepPhase = "crawl_rank";
			placeAnywhereStepRebuiltDomain = pass.Domain == null;
#endif
			// CRAWL-SPREAD-DIR-01: the best forward and widest cell near the open goal, not the first cell with any gain.
			if (spread)
			{
				var more = CrawlSpreadStep(queue, item, actor, bi, frame, pass, baseCrawl, link, budget, ref winner, ref variant, ref source, out ranked);
#if CAMEO_DEV_LOGGING
				PlaceAnywhereStepLog(item.Item, (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
#endif
				return more;
			}

			if (pass.Domain == null)
			{
				pass.Limit = holdRank ? 1 : RefineryLearn.Resolve(CrawlKnobs(), "bb.crawl_rank_visits", 4, 1, 64);
				var area = actor.TraitInfoOrDefault<RequiresBuildableAreaInfo>();
				var rects = new List<PlaceAnywhereCA.Rect>();
				if (area == null || player.PlayerActor.Trait<DeveloperMode>().BuildAnywhere)
				{
					var bounds = world.Map.Bounds;
					rects.Add(new PlaceAnywhereCA.Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
				}
				else
				{
					foreach (var provider in PlaceAnywhereProviders().OrderBy(a =>
						frame?.Aim is CPos aim ? (a.Location - aim).LengthSquared : 0).ThenBy(a => a.ActorID))
					{
						var dims = provider.Info.TraitInfoOrDefault<BuildingInfo>()?.Dimensions ?? new CVec(1, 1);
						rects.Add(PlaceAnywhereCA.CandidateRect(provider.Location.X, provider.Location.Y, dims.X, dims.Y,
							bi.Dimensions.X, bi.Dimensions.Y, area.Adjacent));
					}
				}

				frame?.Lead(rects, bi.Dimensions);

				pass.Setback = depot ? DepotSetbackLine(frame) : null;
				pass.SetbackPlan = null;
				if (pass.Setback is DepotSetbackCA.Line front)
				{
					pass.SetbackPlan = baseBuilder.RefineryLawProvider()?.CrawlPlannedFootprintCells;
					rects.Insert(0, DepotSetbackCA.Probe(front, bi.Dimensions));
				}

				pass.Domain = rects.ToArray();
				if (refinery)
					pass.Docks = actor.TraitInfos<DockHostInfo>().Select(d => d.DockOffset).DefaultIfEmpty(WVec.Zero).ToArray();
			}

			bool Legal(CPos cell, ActorInfo info, BuildingInfo shape) =>
				EngineLegal(cell, info, shape, queue.Actor)
				&& !baseBuilder.PlacementMasked(info.Name, cell)
				&& (!holdRank || SpaceGapOk(info, shape, cell));

			var vehicle = depot ? RepairVehicle() : null;
			long Merit(CPos cell, BuildingInfo shape, int rank)
			{
				var index = 0;
				if (rank == 1 && frame != null)
				{
					frame.Evaluate(shape, cell, out _, out var goal, link);
					if (goal.HasValue)
						index = frame.Goals.IndexOf(goal.Value);
				}

				var distance = depot && frame?.Lane is CPos lane ? (cell - lane).LengthSquared : 0;
				var noAccess = depot && !Approach(vehicle, cell, shape.Dimensions);
				if (pass.Setback is DepotSetbackCA.Line line)
				{
					var planned = BaseBuilderBotModuleCA.CrawlFootprintBlocked(pass.SetbackPlan, shape, cell);
					var beyond = planned ? DepotSetbackCA.MaxBeyond : DepotSetbackCA.CellsBeyond(line, cell, shape.Footprint);
					return DepotSetbackCA.Merit(!planned && DepotSetbackCA.Behind(line, cell, shape.Footprint), rank, beyond,
						DepotSetbackCA.DistanceSq(line, cell, shape.Dimensions), LostHere(cell), noAccess);
				}

				var lost = LostHere(cell);
				var original = CrawlPlacementOrder.Preference(rank, index, distance, lost, noAccess);
				return lost && PreferUnlost(actor) ? LostCellLinkCA.Merit(original, lost) : original;
			}

			int Score(CPos cell)
			{
				var rank = frame == null ? 2 : frame.Evaluate(bi, cell, out _, out _, link);
				if (!refinery)
					return rank;

				var law = baseBuilder.RefineryLawProvider();
				var tier = law?.RefinerySpacingActive == true ? law.RefinerySiteSpacingTier(cell) : RefineryDemand.SpacingAllowed;
				var spacing = tier == RefineryDemand.SpacingAllowed ? 0 : tier == RefineryDemand.SpacingFallbackOnly ? 1 : 2;
				var serving = Serves(actor, bi, queue.Actor, cell, pass.Docks);
				return CrawlPlacementOrder.ReleasedOrder(serving, spacing, rank);
			}

			var step = PlaceAnywhereCA.Scan(pass.Domain, pass.Cursor, CrawlPlacementOrder.CursorSlots(budget, refinery), pass.Seen, cell =>
			{
				if (!Legal(cell, actor, bi))
					return false;

				var score = Score(cell);
				if (refinery)
				{
					// Keep the raw 4-wide spacing bands for the visit and serving checks.
					var service = CrawlPlacementOrder.SaferService(score, LostHere(cell));
					if (service < pass.BestService)
					{
						pass.BestService = service;
						pass.Best = score;
						pass.Site = cell;
					}

					return service == 0 || (pass.Visits >= pass.Limit && score < 4);
				}
				else if (score < pass.Choices.Length)
				{
					var merit = Merit(cell, bi, score);
					if (merit < pass.Merits[score])
					{
						pass.Merits[score] = merit;
						pass.Choices[score] = cell;
					}

					return merit == 0;
				}

				return false;
			});
			pass.Cursor = step.Next;
#if CAMEO_DEV_LOGGING
			placeAnywhereStepTested = step.Tested;
			void LogVisit() => PlaceAnywhereStepLog(item.Item, (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0
				/ System.Diagnostics.Stopwatch.Frequency);
#endif
			pass.Visits++;
			var deadline = holdRank || baseBuilder.ReadyOrderDeadline(item) || CrawlPlacementOrder.Deadline(ReadyWatchdogOn, world.WorldTick,
				baseBuilder.CrawlReadyAt(item), baseBuilder.Info.ReadyWatchdogTicks);
			if (CrawlPlacementOrder.ContinueRanking(deadline, step.Found != null, step.Complete,
				pass.Visits, pass.Limit, refinery, pass.Best))
			{
#if CAMEO_DEV_LOGGING
				LogVisit();
#endif
				return true;
			}

			pass.Done = true;
			winner = null;
			var best = int.MaxValue;
			var bestMerit = long.MaxValue;
			if (pass.Preferred is CPos first)
			{
				var info = CrawlVariant(actor, pass.Variant);
				if (info.TraitInfoOrDefault<BuildingInfo>() is { } shape && Legal(first, info, shape))
				{
					winner = first;
					variant = pass.Variant;
					source = pass.Source;
					ranked = true;
					best = frame == null ? 2 : frame.Evaluate(shape, first, out _, out _, link);
					bestMerit = Merit(first, shape, best);
					if (best == 3)
					{
						winner = null;
						variant = 0;
					}
				}
			}

			if (refinery)
				pass.Choices[0] = pass.Site;

			foreach (var candidate in pass.Choices)
			{
				if (candidate is not CPos cell || !Legal(cell, actor, bi))
					continue;

				var score = Score(cell);
				var merit = refinery ? score : Merit(cell, bi, score);
				if (refinery ? !CrawlPlacementOrder.TakeRefinery(score, best, deadline) : merit >= bestMerit)
					continue;

				bestMerit = merit;
				best = score;
				winner = cell;
				variant = 0;
				source = "crawl_rank";
				ranked = true;
			}

			if (!refinery && pass.Setback == null && CrawlPlacementOrder.WaitForGain(pass.WaitForGain, ReadyWatchdogOn, deadline, best))
			{
				// Revisit a newly published field with a fresh window, on the same paid clock.
				pass.Done = false;
				pass.Domain = null;
				pass.Cursor = default;
				pass.Seen = new HashSet<CPos>();
				pass.Visits = 0;
				Array.Clear(pass.Choices);
				Array.Fill(pass.Merits, long.MaxValue);
#if CAMEO_DEV_LOGGING
				LogVisit();
#endif
				return true;
			}

			if (CrawlPlacementOrder.NeedsUnrestricted(refinery, deadline || step.Complete, winner.HasValue))
			{
				// The provider rectangles were only reordered or prefixed. Start the legal
				// pass from zero on the next grant, even if a ranked site went stale.
				var final = unrestrictedPasses.GetValue(item, static _ => new UnrestrictedPass());
				final.Domain = pass.Domain;
				final.Cursor = default;
				final.Tested = 0;
				LogUnrestricted(item.Item, "ready_deadline");
			}

			pass.RankedWinner = winner.HasValue;
			pass.Serving = refinery && winner.HasValue && best < 12;
			pass.Domain = null;
			pass.Seen = null;
#if CAMEO_DEV_LOGGING
			LogVisit();
#endif
			return false;
		}

		sealed class CrawlClaim
		{
			public string Item;
			public CPos Anchor;
			public int Radius, Field;
			public IEnumerator<CPos> Cells;
			public CPos? Relaxed;
			public bool Complete;
		}

		readonly ConditionalWeakTable<Actor, CrawlClaim> claimCursors = new();
		int claimTick = -1;
		int claimLeft;
		bool crawlClaimYield;

		int ClaimLeft()
		{
			if (claimTick != world.WorldTick)
			{
				claimTick = world.WorldTick;
				claimLeft = CrawlGrant();
			}

			return claimLeft;
		}

		CrawlClaim ClaimCursor(Actor producer, string item, CPos anchor, int radius, int field)
		{
			if (claimCursors.TryGetValue(producer, out var pass))
			{
				if (pass.Item == item && pass.Anchor == anchor && pass.Radius == radius && pass.Field == field)
					return pass;

				pass.Cells?.Dispose();
				claimCursors.Remove(producer);
			}

			pass = new CrawlClaim { Item = item, Anchor = anchor, Radius = radius, Field = field };
			claimCursors.Add(producer, pass);
			return pass;
		}

		bool ServedOnRelease(ProductionItem item, CPos cell) =>
			(crawlPasses.TryGetValue(item, out var pass) && pass.Serving && pass.Site == cell) || RefineryGapServes(item, cell);

		bool crawlYardChoice;
		CPos? failedCrawlAim;

		void AwaitCrawlVerdict(ProductionItem item, CPos aim)
		{
			var pass = crawlPasses.GetValue(item, static _ => new CrawlPass());
			pass.FailedAim = aim;
		}

		void SettleCrawl(ProductionItem item, ActorInfo actor, int variant, CPos cell)
		{
			if (!crawlPasses.TryGetValue(item, out var pass) || pass.FailedAim is not CPos aim)
				return;

			pass.FailedAim = null;
			var law = baseBuilder.RefineryLawProvider();
			if (law?.WantedLinkBuilding == item.Item && CurrentCrawl() is { } frame && frame.Aim == aim &&
				frame.Evaluate(CrawlVariant(actor, variant).TraitInfo<BuildingInfo>(), cell, out _, out _, true) >= 2)
				law.CrawlLinkNoAdvance();
		}

		internal bool RanksCrawl(string item) => PlaceAnywhere02On && !baseBuilder.IsFragileType(item) && !baseBuilder.ManagedBunkerType(item)
			&& (!baseBuilder.CreepCrawlOn || !world.Map.Rules.Actors.TryGetValue(item, out var a) || !CreepLinkCA.NeedsCreep(a) || ExtendsArea(a))
			&& baseBuilder.RefineryLawProvider()?.CrawlAdvanceOnly == true;

		int CrawlGrant() => PlaceAnywhereCA.ResolveCellBudget(CrawlKnobs());

		IBotLearnedKnobs CrawlKnobs()
		{
			if (!placeAnywhereKnobsResolved)
			{
				placeAnywhereKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				placeAnywhereKnobsResolved = true;
			}

			return placeAnywhereKnobs;
		}

		CrawlPlacementProof MeasureCrawl(ActorInfo actor, int variant, CPos cell, string source,
			bool refinery, bool committed, bool baseCrawl = false)
		{
#if CAMEO_DEV_LOGGING
			using var bbStep = BbStepScope.Step(baseBuilder.BbSpikeActive, BbStep.Rank);
#endif
			if (baseBuilder.IsFragileType(actor.Name))
				return default;

			_ = CurrentCrawl();
#if CAMEO_DEV_LOGGING
			var frame = crawlFrame;

			var info = CrawlVariant(actor, variant);
			var bi = info.TraitInfoOrDefault<BuildingInfo>();
			var known = bi != null && frame != null;
			var delta = 0;
			CPos? goal = null;
			var link = baseCrawl || baseBuilder.RefineryLawProvider()?.WantedLinkBuilding == actor.Name;
			var rank = known ? frame.Evaluate(bi, cell, out delta, out goal, link) : 2;
			var serves = refinery && committed;
			var tier = CrawlPlacementOrder.Tier(refinery, serves, rank);
			var reason = !known ? "no_goal_or_frontier" : rank == 3 ? "planned_conflict" :
				rank == 2 ? "no_gain" : rank == 1 ? "alternate" : "current";
			if (refinery && !serves)
				reason = "nonserving_" + reason;
			return new CrawlPlacementProof(tier, rank < 2, known, delta, goal, reason, source, world.WorldTick,
				Gap: refinery ? baseBuilder.RefineryLawProvider()?.RefineryResourceGap(actor.Name, cell) ?? int.MaxValue : int.MaxValue,
				GapPhase: source == "released_pa" ? refineryGapPhase : null);
#else
			return default;
#endif
		}
	}
}
