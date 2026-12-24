#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public static class YardSiteSelectionCA
	{
		public const int WaitTicks = 1500;

		public static bool Ready(long seen, long ownOnRoute, bool enemySide, bool accepted) =>
			(!enemySide && seen == 0) || (accepted && ownOnRoute >= Math.Max(1L, seen));

		public readonly record struct WaitClock(int Since, int? OrderedAt = null, int AbortedTrips = 0)
		{
			public bool LocalOnly => AbortedTrips >= 3;
			public int WaitedAt(int now) => Math.Max(0, (OrderedAt ?? now) - Since);
			public bool Expired(int now) => LocalOnly || WaitedAt(now) >= WaitTicks;
			public WaitClock Order(int now) => this with { OrderedAt = OrderedAt ?? now };
			public WaitClock Abort(int now) => new(now - WaitedAt(now), null, OrderedAt.HasValue ? Math.Min(3, AbortedTrips + 1) : AbortedTrips);
		}

		public static (long Threat, int Length) Rank(long threat, int path) => (threat, path);
	}

	public partial class ExpansionPlannerBotModule
	{
		const int YardRouteCells = 2400; // Fixed search work budget, not a behaviour threshold.
		const int YardAnnulusChecks = 24;
		const int YardProbeRetry = 250;

		readonly record struct YardCandidate(FieldScore Field, bool McvField, bool Local = false);
		sealed class YardProof
		{
			public YardCandidate Candidate;
			public CPos Cell;
			public List<CPos> Path;
			public long Threat;
		}

		sealed class YardSearch
		{
			public Actor Mcv;
			public CPos Start;
			public YardSiteSelectionCA.WaitClock Clock;
			public int RetryAt;
			public int Next;
			public int NextLocal;
			public int LocalCursor;
			public bool FallbackExtensionTurn;
			public int GeometryField = -1;
			public CPos[] Geometry = [];
			public readonly Dictionary<int, int> FieldCursors = [];
			public int GuardUntil;
			public CPos? FinalCell;
			public List<YardCandidate> Fields;
			public readonly List<YardProof> Proved = [];
			public int ProofRevision;
			public BotProtectionRequest? Guard;
		}

		readonly Dictionary<uint, YardSearch> yardSiteSearches = [];
		readonly List<BotProtectionRequest> yardProtectionView = [];
		readonly List<CPos> yardSeenBases = [];
		BotClaimEpisodeCounter yardGuardEpisodes;
		IBotYardEscortStatus[] yardEscortProviders;
		AblationLatch ablateYardSelection;
		int yardEnemyBasesTick = -1;

		bool YardSiteSelectionOn => LawActive && Info.YardSiteSafe01B && McvSingleIssuerArmed
			&& !ablateYardSelection.Off(player, AblationIds.YardSiteSafe01B);

		bool YardSiteSelectionApplies(Actor mcv) => YardSiteSelectionOn && ownYardCells.Count > 0
			&& mcv.Info.HasTraitInfo<MobileInfo>() && RoleOf(mcv.Info) == McvRole.Expansion;

		IReadOnlyList<BotProtectionRequest> YardProtectionRequests(IReadOnlyList<BotProtectionRequest> crawl)
		{
			if (yardSiteSearches.Count == 0)
				return crawl;

			yardProtectionView.Clear();
			yardProtectionView.AddRange(crawl);
			var now = world.WorldTick;
			foreach (var state in yardSiteSearches.Values)
			{
				if (state.Guard is not { } guard || state.Mcv.Owner != player || !state.Mcv.IsInWorld || state.Mcv.IsDead)
					continue;

				if (state.GuardUntil > now)
					guard = guard with { ExpiresTick = Math.Min(state.GuardUntil, now + Info.EscortRequestTicks) };
				if (guard.ExpiresTick >= now)
				{
					state.Guard = guard;
					yardProtectionView.Add(guard);
				}
			}

			return yardProtectionView;
		}

		bool YardEnemySide(CPos cell, int now)
		{
			if (yardEnemyBasesTick < 0 || now - yardEnemyBasesTick >= 25)
			{
				yardEnemyBasesTick = now;
				yardSeenBases.Clear();
				var fog = self.TraitsImplementing<MasterAiBotModule>().FirstEnabledTraitOrDefault()?.Situation;
				if (fog != null)
					foreach (var enemy in world.Players)
						if (player.RelationshipWith(enemy) == PlayerRelationship.Enemy)
							foreach (var remembered in fog.Remembered(enemy))
								if (remembered.BaseBuilding)
									yardSeenBases.Add(remembered.Location);
			}

			return McvSafePolicyCA.NearerToEnemyStart(cell, yardSeenBases, ownYardCells);
		}

		static int YardDistanceLowerBound(CPos source, CPos target)
		{
			var delta = target - source;
			return Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y));
		}

		void StartYardCandidates(YardSearch search, int now)
		{
			var mcv = search.Mcv;
			var reserved = McvReservationCenters(mcv.ActorID);
			var crawl = ActiveCrawlField();
			search.Fields = LastScores
				.Where(f => LongMcvFieldEligible(f, reserved, crawl) && !YardFieldBlocked(mcv, f.Center))
				.Select(f => new YardCandidate(f, McvFieldSideOf(f) == McvFieldSide.Far))
				.OrderByDescending(c => c.McvField).ThenBy(c => YardDistanceLowerBound(search.Start, c.Field.Center))
				.ThenBy(c => c.Field.Index).ToList();
			search.Next = 0;
			search.GeometryField = -1;
			search.RetryAt = now + YardProbeRetry;
		}

		static void ResetYardProofs(YardSearch search, CPos start, bool keepGuard)
		{
			search.Start = start;
			search.Proved.Clear();
			search.Fields = null;
			search.FinalCell = null;
			search.GuardUntil = 0;
			search.NextLocal = 0;
			search.LocalCursor = 0;
			if (!keepGuard)
				search.Guard = null;
		}

		BotMcvPlan YardSiteAnswer(Actor mcv)
		{
			var now = world.WorldTick;
			var id = mcv.ActorID;
			if (!yardSiteSearches.TryGetValue(id, out var search))
			{
				search = new YardSearch { Mcv = mcv, Start = mcv.Location, Clock = new YardSiteSelectionCA.WaitClock(now) };
				yardSiteSearches[id] = search;
			}
			else if (search.Start != mcv.Location)
				ResetYardProofs(search, mcv.Location, true);

			var expired = search.Clock.Expired(now);
			var safe = McvSafeBegin();
			if (safe == null || mcv.TraitOrDefault<Mobile>() is not { } mobile || DeployProfile(mcv) is not { } profile)
				return expired ? BotMcvPlan.NoLegalSite() : BotMcvPlan.Deferred();

			var localOnly = search.Clock.LocalOnly;
			if (!localOnly && (search.Fields == null || (search.Next >= search.Fields.Count && now >= search.RetryAt)))
				StartYardCandidates(search, now);

			var zones = McvLadderZones(now);
			if (localOnly && CanDeployYardHere(mcv, mcv.Location, profile, zones, now))
			{
				search.FinalCell = mcv.Location;
				search.Guard = null;
				RecordYardSelection(mcv, "trip_limit_here", mcv.Location, null, 0, "not_needed");
				return BotMcvPlan.DeployHere(mcv.Location);
			}

			if (CanHandOutYardProof(search, safe, zones, profile, expired, out var plan))
				return plan;

			var hasField = !localOnly && search.Next < search.Fields.Count;
			var localDue = now >= search.NextLocal && !search.Proved.Any(p => p.Candidate.Local);
			var local = localDue && (expired ? search.FallbackExtensionTurn || !hasField : search.Clock.WaitedAt(now) >= 1000 || !hasField);
			var provedBefore = search.ProofRevision;
			if (local)
				ProbeYardExtension(search, safe, mobile, zones, profile, now);
			else if (hasField)
				ProbeYardField(search, safe, mobile, zones, profile, expired);

			if (expired)
				search.FallbackExtensionTurn = !local;

			if (search.ProofRevision != provedBefore && CanHandOutYardProof(search, safe, zones, profile, expired, out plan))
				return plan;

			return expired ? BotMcvPlan.NoLegalSite() : BotMcvPlan.Deferred();
		}

		bool CanDeployYardHere(Actor mcv, CPos cell, (ActorInfo Info, BuildingInfo Building, CVec Offset) profile,
			IReadOnlyList<McvThreatZone> zones, int now) =>
			McvLadderCellOk(mcv, cell, profile, zones, now, false)
			&& !YardEnemySide(cell, now) && !ActiveMcvSiteReserved(cell, mcv.ActorID) && !ExpansionClaims.ClaimedByAlly(player, cell)
			&& YardCover(cell).Seen == 0;

		void ProbeYardField(YardSearch search, McvSafeContext safe, Mobile mobile, IReadOnlyList<McvThreatZone> zones,
			(ActorInfo Info, BuildingInfo Building, CVec Offset) profile, bool fallback)
		{
			var candidate = search.Fields[search.Next];
			var field = candidate.Field;
			var mcv = search.Mcv;
			if (YardFieldBlocked(mcv, field.Center) || !LongMcvFieldEligible(field, mcv.ActorID))
			{
				search.Next++;
				return;
			}

			if (search.GeometryField != field.Index)
			{
				var annulus = deployAnnulus ??= DeployAnnulusRadii();
				search.GeometryField = field.Index;
				search.Geometry = world.Map.FindTilesInAnnulus(field.Center, annulus.Min, annulus.Max)
					.OrderBy(c => (c - field.Center).LengthSquared).ThenBy(c => c.X).ThenBy(c => c.Y).ToArray();
			}

			var cursor = search.FieldCursors.GetValueOrDefault(field.Index);
			if (cursor >= search.Geometry.Length)
				cursor = 0;

			var end = Math.Min(search.Geometry.Length, cursor + YardAnnulusChecks);
			while (cursor < end)
			{
				var cell = search.Geometry[cursor];
				if ((!fallback || !YardEnemySide(cell, safe.Now))
					&& McvLadderCellOk(mcv, cell, profile, zones, safe.Now, false))
				{
					if (TryYardProbe(search, safe, mobile, candidate, cell, fallback))
					{
						cursor++;
						search.Next++;
					}

					search.FieldCursors[field.Index] = cursor;
					return;
				}

				cursor++;
			}

			search.FieldCursors[field.Index] = cursor;
			if (cursor >= search.Geometry.Length)
				search.Next++;
		}

		void ProbeYardExtension(YardSearch search, McvSafeContext safe, Mobile mobile, IReadOnlyList<McvThreatZone> zones,
			(ActorInfo Info, BuildingInfo Building, CVec Offset) profile, int now)
		{
			var mcv = search.Mcv;
			if (LastScores.Count == 0)
			{
				search.NextLocal = now + YardProbeRetry;
				return;
			}

			var home = ownYardCells.OrderBy(c => (c - mcv.Location).LengthSquared).First();
			var target = LastScores.Where(f => f.Hops > 0 && !YardFieldBlocked(mcv, f.Center))
				.OrderBy(f => (f.Center - home).LengthSquared).ThenBy(f => f.Index).FirstOrDefault();
			if (target.Value <= 0)
			{
				search.NextLocal = now + YardProbeRetry;
				return;
			}

			var distance = (target.Center - home).LengthSquared;
			var cells = world.Map.FindTilesInAnnulus(home, 2, Math.Max(2, Info.ReachCells + 2))
				.Where(c => (c - target.Center).LengthSquared < distance)
				.OrderBy(c => (c - mcv.Location).LengthSquared).ThenBy(c => c.X).ThenBy(c => c.Y).ToArray();
			if (search.LocalCursor >= cells.Length)
				search.LocalCursor = 0;

			var end = Math.Min(cells.Length, search.LocalCursor + YardAnnulusChecks);
			while (search.LocalCursor < end)
			{
				var candidate = cells[search.LocalCursor];
				if (!YardEnemySide(candidate, now) && McvLadderCellOk(mcv, candidate, profile, zones, now, false))
				{
					if (TryYardProbe(search, safe, mobile, new YardCandidate(target, false, true), candidate))
						search.LocalCursor++;
					break;
				}

				search.LocalCursor++;
			}

			search.NextLocal = search.LocalCursor >= cells.Length ? now + YardProbeRetry : now + 1;
			if (search.LocalCursor >= cells.Length && search.Clock.Expired(now))
				RecordYardSelection(mcv, "no_safe_cell", mcv.Location, null, 0, null);
		}

		bool TryYardProbe(YardSearch search, McvSafeContext safe, Mobile mobile, YardCandidate candidate, CPos cell, bool fallback = false)
		{
			var mcv = search.Mcv;
			var (_, seen) = YardCover(cell);
			var enemySide = YardEnemySide(cell, safe.Now);
			if ((fallback || !candidate.McvField) && (enemySide || seen > 0))
				return true;

			var route = YardSiteRoute(mcv, mobile, safe, cell);
			if (route.Status == SafeRouteCA.Status.Deferred)
				return false;

			if (route.Status == SafeRouteCA.Status.Overrun)
				RecordYardSelection(mcv, "route_overrun", cell, candidate.Field.Center, 0, null);

			if (route.Status != SafeRouteCA.Status.Found || route.Path.Count == 0 || route.Path[^1] != cell
				|| McvSafePolicyCA.PathCrossesZone(route.Path, safe.Zones, safe.Now))
				return true;

			search.Proved.RemoveAll(p => candidate.Local ? p.Candidate.Local : !p.Candidate.Local && p.Candidate.Field.Index == candidate.Field.Index);
			search.Proved.Add(new YardProof { Candidate = candidate, Cell = cell, Path = route.Path.ToList(), Threat = seen });
			search.ProofRevision++;
			return true;
		}

		bool TryYardSafetyVia(Actor mcv, Mobile mobile, McvSafeContext safe, CPos cell, out ImmutableArray<CPos> via, bool retreat = false)
		{
			via = ImmutableArray<CPos>.Empty;
			if (!YardSiteSelectionOn)
				return McvSafeRoute(safe, mcv, cell, true, out var legacy) && legacy != null && McvPlanVia(safe, mcv, cell, legacy, out via);

			var route = YardSiteRoute(mcv, mobile, safe, cell, retreat);
			return route.Status == SafeRouteCA.Status.Found && route.Path.Count > 0 && route.Path[^1] == cell
				&& !McvSafePolicyCA.PathCrossesZone(route.Path, safe.Zones, safe.Now)
				&& McvPlanVia(safe, mcv, cell, route.Path.ToList(), out via);
		}

		SafeRouteCA.Result YardSiteRoute(Actor mcv, Mobile mobile, McvSafeContext safe, CPos cell, bool retreat = false)
		{
			if (mcv.Location == cell)
				return new SafeRouteCA.Result(SafeRouteCA.Status.Found, new[] { cell }, 0);

			if (mobile.PathFinder is not PathFinder finder)
				return new SafeRouteCA.Result(SafeRouteCA.Status.NoPath, Array.Empty<CPos>(), 0);

			var zoneCost = safe.P(nameof(SquadManagerBotModuleCAInfo.AggTeamMcvPathCostPerCell));
			// Damage is already being handled here. An urgent retreat cannot queue behind a speculative field probe.
			return SafeRouteCA.For(player).Find(new SafeRouteCA.Request(world.WorldTick, retreat ? "mcv_yard_retreat" : "mcv_yard_site", 0,
				retreat ? null : 1, retreat ? 0 : YardRouteCells,
				c => McvSafePolicyCA.PathCost(c, safe.Zones, safe.Now, zoneCost),
				cost => finder.FindPathToTargetCell(mcv, new[] { mobile.ToCell }, cell, BlockedByActor.Immovable, cost, laneBias: false),
				NormalizeFrom: mcv.Location));
		}

		bool CanHandOutYardProof(YardSearch search, McvSafeContext safe, IReadOnlyList<McvThreatZone> zones,
			(ActorInfo Info, BuildingInfo Building, CVec Offset) profile, bool fallback, out BotMcvPlan plan)
		{
			plan = default;
			var mcv = search.Mcv;
			var now = safe.Now;
			var ranked = search.Proved.Where(p => fallback ? !search.Clock.LocalOnly || p.Candidate.Local : p.Candidate.McvField)
				.OrderBy(p => p.Candidate.Local).ThenBy(p => YardSiteSelectionCA.Rank(p.Threat, p.Path.Count)).ThenBy(p => p.Candidate.Field.Index);
			foreach (var proof in ranked.Take(3).ToArray())
			{
				var field = proof.Candidate.Field;
				var fieldCenter = field.Center;
				if ((!proof.Candidate.Local && !LongMcvFieldEligible(field, mcv.ActorID)) || YardFieldBlocked(mcv, fieldCenter)
					|| !McvLadderCellOk(mcv, proof.Cell, profile, zones, now, false)
					|| McvSafePolicyCA.PathCrossesZone(proof.Path, safe.Zones, now))
				{
					search.Proved.Remove(proof);
					continue;
				}

				var (own, seen) = YardCover(proof.Cell);
				var enemySide = YardEnemySide(proof.Cell, now);
				if (fallback && (enemySide || seen > 0))
				{
					search.Proved.Remove(proof);
					continue;
				}

				var needsCover = enemySide || seen > 0;
				if (needsCover)
				{
					var midCover = YardCover(proof.Path[proof.Path.Count / 2]).Own;
					own = Math.Max(own, midCover);
					if (!YardSiteSelectionCA.Ready(seen, own, enemySide, YardAccepted(search, proof, seen, now)))
						continue;
				}
				if (!fallback && search.Next < search.Fields.Count && search.Fields[search.Next].McvField
					&& (seen > 0 || YardDistanceLowerBound(search.Start, search.Fields[search.Next].Field.Center)
						- (deployAnnulus ??= DeployAnnulusRadii()).Max < proof.Path.Count - 1))
					continue;

				if (!McvPlanVia(safe, mcv, proof.Cell, proof.Path, out var via, seen > 0 && own >= seen ? proof.Cell : null))
				{
					search.Proved.Remove(proof);
					continue;
				}

				var registry = ExpansionClaims;
				if (proof.Candidate.Local && (ActiveMcvSiteReserved(proof.Cell, mcv.ActorID) || registry.ClaimedByAlly(player, proof.Cell)))
				{
					search.Proved.Remove(proof);
					continue;
				}

				var tracked = expansionMcvSites.TryGetValue(mcv.ActorID, out var prior);
				var claim = default(ExpansionClaim);
				var team = ExpansionClaimOn && registry.Claims.TryGetValue((player, fieldCenter), out claim)
					&& !claim.Lease && (AvailableUnboundClaim(claim) || claim.ActorId == mcv.ActorID);
				if (!proof.Candidate.Local && !McvLadderHandOut(mcv, field, safe, proof.Path, via, now, proof.Cell))
				{
					search.Proved.Remove(proof);
					continue;
				}

				if (tracked && prior != fieldCenter)
					ReleaseTeamClaimOnAbort(mcv.ActorID);
				if (team && !proof.Candidate.Local)
				{
					registry.Claims[(player, fieldCenter)] = claim with { ActorId = mcv.ActorID, RequestId = 0 };
					expansionMcvSites[mcv.ActorID] = fieldCenter;
					expansionMcvRecoveryHints.Remove(mcv.ActorID);
				}

				RecordYardSelection(mcv, fallback ? "fallback" : team ? "team_claim" : "field", proof.Cell, fieldCenter, proof.Path.Count - 1,
					needsCover ? "accepted" : "not_needed");
				search.FinalCell = proof.Cell;
				if (!needsCover)
					search.Guard = null;

				plan = BotMcvPlan.RecoverAtField(proof.Cell, fieldCenter, via, 0);
				return true;
			}

			return false;
		}

		void YardSelectionReceipt(uint id, in BotMcvPlan plan, BotMcvPlanOutcome outcome)
		{
			if (!yardSiteSearches.TryGetValue(id, out var search) || !search.FinalCell.HasValue || search.FinalCell != plan.Cell)
				return;

			var now = world.WorldTick;
			if (outcome == BotMcvPlanOutcome.Ordered)
			{
				search.Clock = search.Clock.Order(now);
				// An accepted guard must stay assigned during the drive, not merely at hand-out.
				search.GuardUntil = now + YardSiteSelectionCA.WaitTicks;
			}
			else if (outcome is BotMcvPlanOutcome.Deployed or BotMcvPlanOutcome.Lost)
				yardSiteSearches.Remove(id);
			else if (outcome is BotMcvPlanOutcome.Abandoned or BotMcvPlanOutcome.Revoked)
			{
				search.Clock = search.Clock.Abort(now);
				ResetYardProofs(search, search.Mcv.Location, false);
			}
			else if (outcome == BotMcvPlanOutcome.Rejected && search.GuardUntil == 0)
			{
				search.Proved.RemoveAll(p => p.Cell == search.FinalCell);
				search.FinalCell = null;
				search.Guard = null;
			}
		}

		bool YardSelectionAllowsArrival(Actor mcv, CPos actual, long own, long seen)
		{
			var now = world.WorldTick;
			var enemySide = YardEnemySide(actual, now);
			if (!enemySide && seen == 0)
				return true;

			var accepted = yardSiteSearches.TryGetValue(mcv.ActorID, out var search)
				&& search.Guard is { } guard && search.GuardUntil > now
				&& yardEscortProviders != null && yardEscortProviders.Any(p => p.YardEscortAccepted(guard));
			return YardSiteSelectionCA.Ready(seen, own, enemySide, accepted);
		}

		bool YardAccepted(YardSearch search, YardProof proof, long seen, int now)
		{
			var end = now + Math.Max(0, YardSiteSelectionCA.WaitTicks - search.Clock.WaitedAt(now));
			if (search.Guard is not { } request || request.Location != proof.Cell)
			{
				if (search.Guard is { } other && other.ExpiresTick >= now)
					return false;

				yardGuardEpisodes ??= new BotClaimEpisodeCounter(player.InternalName, YardEscortChannel.Provider, 0);
				request = new BotProtectionRequest(proof.Cell, (int)Math.Min(int.MaxValue, Math.Max(seen, CrawlEscortValue())),
					Math.Min(end, now + Info.EscortRequestTicks), yardGuardEpisodes.Admit());
			}
			else
				request = request with { ExpiresTick = Math.Min(end, now + Info.EscortRequestTicks) };

			search.Guard = request;
			yardEscortProviders ??= player.PlayerActor.TraitsImplementing<IBotYardEscortStatus>().ToArray();
			return yardEscortProviders.Any(p => p.YardEscortAccepted(request));
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RecordYardSelection(Actor mcv, string reason, CPos actual, CPos? field, int length, string cover)
		{
#if CAMEO_DEV_LOGGING
			var hub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			if (hub?.Decisions.Enabled != true)
				return;

			hub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "mcv_expansion")
				.Str("decision", "yard_site_rank").Int("seat", Array.IndexOf(world.Players, player)).Long("mcv_id", mcv.ActorID)
				.Str("reason", reason).Int("cx", actual.X).Int("cy", actual.Y).Int("field_x", field?.X ?? -1).Int("field_y", field?.Y ?? -1)
				.Int("path_cells", length).Str("cover", cover ?? "unknown"));
#endif
		}
	}
}
