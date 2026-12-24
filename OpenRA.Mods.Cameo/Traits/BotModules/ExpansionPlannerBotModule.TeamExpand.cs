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
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using OpenRA.Primitives;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class ExpansionPlannerBotModule
	{
		const int TeamExpandEpochTicks = 250;
		const int TeamExpandAtlasZoneRadius = 10;
		static readonly ConditionalWeakTable<World, ExpansionRegistry> ExpansionRegistries = new();

		readonly record struct ExpansionSite(CPos Center, CPos[] Cells, int Spreaders);
		readonly record struct ExpansionBid(OpenRA.Player Player, int Deadline, int Limit, CPos[] Sites);
		// Lease = an actor-bound claim a planner published at an MCV hand-out (EXPAND-FIX-01 F3). It is derived state: the claim itself is never saved (the lease it follows is, McvLeasePublish: McvLeaseSave, and a load publishes the claim again), not counted against a bid limit, and kept alive by SweepLeaseClaims, not by the team-expansion reconcile.
		readonly record struct ExpansionClaim(OpenRA.Player Player, int Expires, uint? ActorId = null, long RequestId = 0, bool Lease = false);
		const string ExpansionSaveKey = "TeamExpansionV2";
		const int ExpansionSaveVersion = 4;
		internal sealed record SavedClaim(int X, int Y, int Expires, uint? ActorId, long RequestId = 0);
		internal sealed record SavedMcv(uint ActorId, SavedCell Site);
		internal sealed record SavedCell(int X, int Y)
		{
			public CPos ToCell() => new(X, Y);
		}

		/// <summary>
		/// One expansion MCV request waiting for its unit, in request order (FIFO). ProducerId is the factory the request was issued to
		/// when the requester knows it (null = unknown). Plain ints so the record round-trips through JSON.
		/// RESERVED: ProducerId is never filled today. IBotRequestUnitProduction carries no producer/lane info, so every request binds by
		/// the FIFO fallback (oldest of the same type). It stays reserved until ENG-MCV-DEFER-01 (deferred engine MCV work) gives lane info.
		/// </summary>
		internal sealed record PendingExpansion(int X, int Y, int Since, string Type, uint? ProducerId = null, long RequestId = 0)
		{
			public CPos Cell() => new(X, Y);
		}

		// V3 adds planner-local request ownership; V4 separates non-reserving recovery hints. Keep the V2 key so older saves can be read.
		internal sealed record SavedExpansion(int Version, int Epoch, SavedClaim[] Claims, SavedMcv[] Mcvs, SavedCell[] BidSites, int BidDeadline,
			int BidLimit, PendingExpansion[] Pending, int ForecastTick, int Deadline, long Stock, SavedCell[] Observed,
			long NextRequestId = 1, SavedMcv[] RecoveryHints = null);

		/// <summary>The save text: base64 of the JSON of one planner's state. A damaged or foreign text decodes to null, never throws.</summary>
		internal static class ExpansionSave
		{
			public static string Encode(SavedExpansion state) => Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(state));

			public static SavedExpansion Decode(string text)
			{
				if (string.IsNullOrEmpty(text))
					return null;

				try
				{
					var state = JsonSerializer.Deserialize<SavedExpansion>(Convert.FromBase64String(text));
					if (state == null || (state.Version != 2 && state.Version != 3 && state.Version != ExpansionSaveVersion))
						return null;

					// Missing arrays remain backward compatible, but null elements cannot be restored.
					if (state.Claims?.Any(c => c == null) == true ||
						state.Mcvs?.Any(m => m == null || m.Site == null) == true ||
						state.BidSites?.Any(c => c == null) == true ||
						state.Pending?.Any(p => p == null) == true ||
						state.Observed?.Any(c => c == null) == true ||
						state.RecoveryHints?.Any(m => m == null || m.Site == null) == true)
						return null;

					state = state with
					{
						Claims = state.Claims ?? [],
						Mcvs = state.Mcvs ?? [],
						BidSites = state.BidSites ?? [],
						Pending = state.Pending ?? [],
						Observed = state.Observed ?? [],
						RecoveryHints = state.RecoveryHints ?? [],
					};

					if (state.Pending.Any(p => string.IsNullOrEmpty(p.Type)) ||
						state.Claims.Select(c => (c.X, c.Y)).Distinct().Count() != state.Claims.Length ||
						state.Mcvs.Select(m => m.ActorId).Distinct().Count() != state.Mcvs.Length ||
						state.Mcvs.Select(m => (m.Site.X, m.Site.Y)).Distinct().Count() != state.Mcvs.Length ||
						state.RecoveryHints.Select(m => m.ActorId).Distinct().Count() != state.RecoveryHints.Length ||
						state.RecoveryHints.Any(h => state.Mcvs.Any(m => m.ActorId == h.ActorId)) ||
						state.Pending.Select(p => (p.X, p.Y)).Distinct().Count() != state.Pending.Length ||
						!ActorClaimsMatchSavedMcvs(state.Claims, state.Mcvs))
						return null;

					if (state.Version < 4 && state.RecoveryHints.Length != 0)
						return null;

					if (state.Version == ExpansionSaveVersion && !SavedMcvsMatchActorClaims(state.Mcvs, state.Claims))
						return null;

					if (state.Version == 2)
						return state.Claims.Any(c => c.RequestId != 0) || state.Pending.Any(p => p.RequestId != 0) ? null : state;

					if (state.NextRequestId <= 0 ||
						state.Pending.Any(p => p.RequestId <= 0 || p.RequestId >= state.NextRequestId) ||
						state.Pending.Select(p => p.RequestId).Distinct().Count() != state.Pending.Length ||
						state.Claims.Any(c => c.RequestId < 0 || (c.RequestId != 0 &&
							(c.ActorId.HasValue || !state.Pending.Any(p => p.RequestId == c.RequestId && p.X == c.X && p.Y == c.Y)))))
						return null;

					return state;
				}
				catch (Exception e) when (e is FormatException or JsonException or NotSupportedException or ArgumentException)
				{
					return null;
				}
			}

			/// <summary>Actor-bound claims must have exactly one reverse actor/site mapping; unclaimed recovery hints are allowed.</summary>
			public static bool ActorClaimsMatchSavedMcvs(IReadOnlyList<SavedClaim> claims, IReadOnlyList<SavedMcv> mcvs)
			{
				var actorClaims = claims.Where(c => c.ActorId.HasValue).ToArray();
				if (actorClaims.Select(c => c.ActorId).Distinct().Count() != actorClaims.Length)
					return false;

				foreach (var claim in actorClaims)
					if (mcvs.Count(m => m.ActorId == claim.ActorId && m.Site.X == claim.X && m.Site.Y == claim.Y) != 1)
						return false;

				return true;
			}

			public static bool HasExactActorClaim(SavedMcv mcv, IReadOnlyList<SavedClaim> claims) =>
				claims.Count(c => c.ActorId == mcv.ActorId && c.X == mcv.Site.X && c.Y == mcv.Site.Y) == 1;

			public static bool SavedMcvsMatchActorClaims(IReadOnlyList<SavedMcv> mcvs, IReadOnlyList<SavedClaim> claims) =>
				mcvs.Count == claims.Count(c => c.ActorId.HasValue) && mcvs.All(m => HasExactActorClaim(m, claims));

			public static void RestoreMcvSiteMappings(SavedExpansion state, IDictionary<uint, CPos> activeSites, IDictionary<uint, CPos> recoveryHints)
			{
				activeSites.Clear();
				recoveryHints.Clear();
				foreach (var mcv in state.Mcvs)
				{
					if (HasExactActorClaim(mcv, state.Claims))
						activeSites[mcv.ActorId] = mcv.Site.ToCell();
					else
						// V2/V3 could persist a planner hint without a live actor claim. Migrate it as non-reserving retry state.
						recoveryHints[mcv.ActorId] = mcv.Site.ToCell();
				}

				foreach (var hint in state.RecoveryHints ?? [])
					recoveryHints[hint.ActorId] = hint.Site.ToCell();
			}
		}

		/// <summary>
		/// FIFO binding of a produced MCV to an expansion request. Only an MCV that answers a request binds: with no live construction yard the
		/// unit is a recovery or bootstrap MCV and never binds (recovery keeps priority); crate and mission MCVs never raise a production event.
		/// A request that recorded its factory binds first on that factory; otherwise the oldest request of the same type.
		/// </summary>
		internal static class ExpansionRequestBinder
		{
			public static int Match(IReadOnlyList<PendingExpansion> pending, string producedType, uint producerId, bool hasLiveYard)
			{
				if (!hasLiveYard || producedType == null)
					return -1;

				for (var i = 0; i < pending.Count; i++)
					if (pending[i].Type == producedType && pending[i].ProducerId == producerId)
						return i;

				for (var i = 0; i < pending.Count; i++)
					if (pending[i].Type == producedType && !pending[i].ProducerId.HasValue)
						return i;

				return -1;
			}
		}

		/// <summary>
		/// When a pending expansion request is real. The production request is a void intent call, so its success is read from the builder's
		/// books afterwards: a request that did not land is never committed, and one whose intent has vanished with nothing queued is
		/// dropped after one epoch instead of blocking new requests for the full timeout.
		/// </summary>
		internal static class ExpansionRequestPolicy
		{
			public static bool ShouldCommit(int requestedCountAfterCall) => requestedCountAfterCall > 0;

			public static bool Orphaned(int ageTicks, bool intentLive, bool inProduction) =>
				ageTicks >= TeamExpandEpochTicks && !intentLive && !inProduction;
		}

		internal static class ExpansionMcvRecoveryPolicy
		{
			public static bool KeepHint(bool liveOwnedExpansionMcv, bool acquiredSite, bool explicitRelease) =>
				liveOwnedExpansionMcv && !acquiredSite && !explicitRelease;

			public static bool MayAcquireSite(bool siteLegal, bool claimAvailable, bool noConflictingAllyClaim) =>
				siteLegal && claimAvailable && noConflictingAllyClaim;
		}

		internal static class CrawlClaimAdmissionPolicy
		{
			public static bool Allows(bool currentCrawlIntent, bool lookaheadOn, bool hasCurrentTarget, bool targetEligible) =>
				!currentCrawlIntent || !lookaheadOn || hasCurrentTarget && targetEligible;
		}

		internal static class ExpansionClaimReservationPolicy
		{
			// Actor-bound claims are live while their holder remains; request/unbound claims reserve only until expiry.
			// Resolve actor state lazily so irrelevant owners and expired unbound claims never trigger actor lookup.
			public static bool ShouldReserve(bool ownerIsSelfOrAlly, bool claimantMatchesOwner, bool actorBound,
				int expires, int now, Func<bool> actorIsLive) =>
				ownerIsSelfOrAlly && claimantMatchesOwner && (actorBound ? actorIsLive?.Invoke() == true : expires > now);
		}

		bool ExpansionRequestLive(IBot bot, string type) =>
			unitBuilders.Any(b => b.RequestedProductionCount(bot, type) > 0);

		bool ExpansionRequestInProduction(string type) =>
			world.ActorsWithTrait<ProductionQueue>().Any(a => a.Actor.Owner == player && a.Trait.AllQueued().Any(i => i.Item == type));

		sealed class ExpansionRegistry
		{
			public ExpansionSite[] Atlas;
			public readonly Dictionary<(OpenRA.Player Owner, CPos Site), ExpansionClaim> Claims = new();
			public readonly Dictionary<OpenRA.Player, ExpansionBid> Bids = new();

			// CRAWL FULL COMMIT S2 (D7, row crawl_team_goal_claim): the crawl goal each bot is committed to, and the goal it reached whose refinery does not stand yet (C8). Separate from
			// the MCV site claims above: a goal claim reserves no site and is never saved (the owner publishes it again at its next plan).
			public readonly Dictionary<OpenRA.Player, CrawlGoalHold.Claim> GoalClaims = new();
			public readonly Dictionary<OpenRA.Player, CrawlGoalHold.Claim> ServedGoalClaims = new();
			// EXPAND-FIX-01 (Workhorse HOLD B1): each bidder is judged by its OWN planner fresh gate, registered by that planner on its first read of the shared registry.
			public readonly Dictionary<OpenRA.Player, Func<CPos, bool>> Admitters = new();
			public int Epoch = -1;

			public bool ClaimedByAlly(OpenRA.Player player, CPos site) =>
				Claims.Keys.Any(k => k.Site == site && (k.Owner == player || k.Owner.IsAlliedWith(player)));

			public void Advance(World world, int now)
			{
				var epoch = now / TeamExpandEpochTicks;
				if (epoch == Epoch)
					return;

				var previousEpoch = Epoch;
				Epoch = epoch;
				foreach (var (site, claim) in Claims.ToArray())
				{
					var holder = claim.ActorId is uint id ? world.GetActorById(id) : null;
					var expired = claim.ActorId.HasValue
						? holder == null || holder.IsDead || !holder.IsInWorld || holder.Owner != claim.Player
						: claim.Expires <= now;
					if (expired || claim.Player.WinState != WinState.Undefined)
						Claims.Remove(site);
				}

				if (previousEpoch + 1 == epoch)
					foreach (var bid in Bids.Values.OrderBy(b => b.Deadline).ThenBy(b => b.Player.ClientIndex).ThenBy(b => b.Player.InternalName, StringComparer.Ordinal))
					{
						if (bid.Player.WinState != WinState.Undefined)
							continue;

						var held = Claims.Values.Count(c => c.Player == bid.Player && !c.Lease);
						foreach (var site in bid.Sites)
						{
							if (held >= bid.Limit)
								break;

							// EXPAND-FIX-01 (Sonnet HOLD point 2): a bid site is claimed only when the fresh gate admits it; a refused site takes no slot.
							if (ClaimedByAlly(bid.Player, site) || !ExpandFixPolicy.AdmitFor(Admitters, bid.Player, site))
								continue;

							Claims.Add((bid.Player, site), new ExpansionClaim(bid.Player, now + 8 * TeamExpandEpochTicks));
							break;
						}
					}

				Bids.Clear();
			}
		}

		AblationLatch ablateExpansionAtlas;
		AblationLatch ablateExpansionForecast;
		AblationLatch ablateExpansionClaim;
		AblationLatch ablateExpansionFloor;
		int expansionForecastTick = -TeamExpandEpochTicks;
		int expansionDeadline = int.MaxValue;
		long expansionPreviousStock;
		readonly HashSet<CPos> expansionObservedCells = new();
		readonly List<PendingExpansion> expansionPending = new();
		long nextExpansionRequestId = 1;
		readonly Dictionary<uint, CPos> expansionMcvSites = new();
		readonly Dictionary<uint, CPos> expansionMcvRecoveryHints = new();
		CPos[] expansionBidSites = [];

		bool ExpansionAtlasOn => Info.TeamExpandAtlas && !ablateExpansionAtlas.Off(player, AblationIds.TeamExpandAtlas);
		bool ExpansionForecastOn => ExpansionAtlasOn && Info.TeamExpandForecast && !ablateExpansionForecast.Off(player, AblationIds.TeamExpandForecast);
		bool ExpansionClaimOn => ExpansionAtlasOn && Info.DriveMcvSite && Info.TeamExpandClaim && !ablateExpansionClaim.Off(player, AblationIds.TeamExpandClaim);
		ExpansionRegistry ExpansionClaims
		{
			get
			{
				var registry = ExpansionRegistries.GetValue(world, _ => new ExpansionRegistry());
				// Workhorse HOLD B1: this planner judges its own bids (registered once, on the first read of the shared registry).
				if (!registry.Admitters.ContainsKey(player))
					registry.Admitters[player] = TeamSiteAdmissible;

				return registry;
			}
		}

		ExpansionSite[] PublicExpansionAtlas()
		{
			var registry = ExpansionClaims;
			if (registry.Atlas != null)
				return registry.Atlas;

			// Map.Resources is the authored layer. The live resource layer is read only for visible cells.
			var spreaders = world.Map.ActorDefinitions
				.Where(d => resourceMap != null && resourceMap.Info.ResourceCreatorTypes.Contains(d.Value.Value))
				.Select(d => new ActorReference(d.Value.Value, d.Value).Get<LocationInit>().Value)
				.Where(c => world.Map.Contains(c))
				.ToHashSet();
			var authored = world.Map.AllCells.Where(c => world.Map.Resources[c].Type != 0).Concat(spreaders);
			registry.Atlas = ResourceFields(authored)
				.SelectMany(cells => RefineryDemand.Zones(cells, TeamExpandAtlasZoneRadius))
				.Select(cells => new ExpansionSite(RefineryDemand.ZoneAnchor(cells), cells.ToArray(), cells.Count(spreaders.Contains)))
				.ToArray();
			return registry.Atlas;
		}

		void ObserveExpansionDepletion(List<CPos> ownRefineries)
		{
			var now = world.WorldTick;
			if (!ExpansionForecastOn || now - expansionForecastTick < TeamExpandEpochTicks || player.Shroud == null)
				return;

			var elapsed = now - expansionForecastTick;
			expansionForecastTick = now;
			var layer = world.WorldActor.TraitOrDefault<IResourceLayer>();
			var values = player.PlayerActor.Info.TraitInfoOrDefault<PlayerResourcesInfo>()?.ResourceValues;
			if (layer == null || values == null || ownRefineries.Count == 0)
			{
				expansionObservedCells.Clear();
				expansionDeadline = int.MaxValue;
				return;
			}

			long stock = 0;
			var observations = new HashSet<CPos>();
			foreach (var site in PublicExpansionAtlas())
			{
				if (!Claimed(site.Center, ownRefineries, Info.ClaimRadiusCells))
					continue;

				foreach (var cell in site.Cells)
				{
					if (!player.Shroud.IsVisible(cell))
						continue;

					observations.Add(cell);
					var res = layer.GetResource(cell);
					if (res.Type != null && values.TryGetValue(res.Type, out var value))
						stock += (long)res.Density * value;
				}
			}

			// Only compare like-for-like observed coverage. Unknown coverage is not exhausted stock.
			var consumed = observations.Count > 0 && expansionObservedCells.SetEquals(observations)
				? expansionPreviousStock - stock : 0;
			expansionDeadline = consumed > 0 && stock <= long.MaxValue / elapsed
				? now + (int)Math.Min(int.MaxValue - now, stock * elapsed / consumed) : int.MaxValue;
			expansionPreviousStock = stock;
			expansionObservedCells.Clear();
			expansionObservedCells.UnionWith(observations);
		}

		void ReconcileExpansionOwnership(IBot bot)
		{
			var now = world.WorldTick;
			var registry = ExpansionClaims;
			registry.Advance(world, now);

			foreach (var (actorId, site) in expansionMcvSites.ToArray())
			{
				var actor = world.GetActorById(actorId);
				if (IsLiveOwnedExpansionMcv(actor))
					continue;

				expansionMcvSites.Remove(actorId);
				expansionMcvRecoveryHints.Remove(actorId);
				ReleaseActorClaim(registry, site, actorId);
			}

			foreach (var actorId in expansionMcvRecoveryHints.Keys.ToArray())
			{
				var actor = world.GetActorById(actorId);
				if (ExpansionMcvRecoveryPolicy.KeepHint(IsOwnedExpansionMcv(actor), acquiredSite: false, explicitRelease: false))
					continue;

				expansionMcvRecoveryHints.Remove(actorId);
			}

			for (var i = expansionPending.Count - 1; i >= 0; i--)
			{
				var pending = expansionPending[i];
				var age = now - pending.Since;
				// A live request or production item can outlast the site lease. Keep its identity.
				if (!ExpansionRequestPolicy.Orphaned(age, ExpansionRequestLive(bot, pending.Type), ExpansionRequestInProduction(pending.Type)))
					continue;

				ReleasePendingClaim(registry, pending);
				expansionPending.RemoveAt(i);
			}

			// Actor-bound claims are valid only when their reverse mapping still names the same live owned MCV.
			// Mappings without claims are retained as actor-specific recovery hints and revalidated before use.
			foreach (var (key, claim) in registry.Claims.Where(kv => kv.Key.Owner == player && kv.Value.ActorId.HasValue && !kv.Value.Lease).ToArray())
			{
				var actorId = claim.ActorId.Value;
				var actor = world.GetActorById(actorId);
				if (claim.Player == player && expansionMcvSites.TryGetValue(actorId, out var mappedSite)
					&& mappedSite == key.Site && IsLiveOwnedExpansionMcv(actor))
					continue;

				registry.Claims.Remove(key);
			}
		}

		bool TryReserveExpansionRequest(IBot bot, int active, ref int targetCount)
		{
			var now = world.WorldTick;
			var registry = ExpansionClaims;
			registry.Advance(world, now);
			var atlas = PublicExpansionAtlas();
			var anchors = TeamExpansionAnchors();
			var limit = MapDiagonalCells() >= Info.TeamExpandLargeMapDiagonal ? Info.TeamExpandLargeClaims : Info.TeamExpandSmallClaims;
			limit = Math.Clamp(limit, 1, 2);

			// Recovery keeps priority: with no live construction yard the MCV module's own recovery owns the next MCV, and no expansion request is raised.
			if (!HasLiveConstructionYard())
				return false;

			RevalidatePendingExpansionSites(registry);

			// The map floor consumes site availability; it does not lift legality or create a second MCV order owner.
			var seats = Math.Max(1, world.Players.Count(p => p.WinState == WinState.Undefined && p.Playable));
			var capacityTarget = 1 + Math.Min(Info.TeamExpandMaxExtraYards, atlas.Length / seats);
			if (Info.TeamExpandCapacityFloor && !ablateExpansionFloor.Off(player, AblationIds.TeamExpandCapacityFloor))
				targetCount = Math.Max(targetCount, capacityTarget);
			var due = expansionDeadline != int.MaxValue && atlas.Any(s =>
				!Claimed(s.Center, anchors, Info.ClaimRadiusCells) &&
				expansionDeadline - now <= TeamExpansionLead(s.Center));
			if (due)
				targetCount = Math.Max(targetCount, active + 1);

			if (expansionPending.Count > 0 || expansionMcvSites.Count >= limit || active >= targetCount)
				return false;

			if (!registry.Bids.ContainsKey(player))
			{
				var candidates = RankExpansionSites(registry, anchors);
				expansionBidSites = candidates;
				registry.Bids.Add(player, new ExpansionBid(player, due ? expansionDeadline : int.MaxValue, limit, candidates));
			}

			return UnboundClaimSites(registry).Any();
		}

		bool AvailableUnboundClaim(ExpansionClaim claim) =>
			claim.Player == player && !claim.ActorId.HasValue && claim.RequestId == 0 && claim.Expires > world.WorldTick;

		bool IsOwnedExpansionMcv(Actor actor) => actor != null && !actor.IsDead
			&& actor.Owner == player && constructionMcvTypes.Contains(actor.Info.Name) && RoleOf(actor.Info) == McvRole.Expansion;

		bool IsLiveOwnedExpansionMcv(Actor actor) => IsOwnedExpansionMcv(actor) && actor.IsInWorld;

		bool ConflictingAllyClaim(ExpansionRegistry registry, CPos site) =>
			registry.Claims.Keys.Any(k => k.Site == site && k.Owner != player && k.Owner.IsAlliedWith(player));

		bool OwnPendingClaim(ExpansionClaim claim, PendingExpansion pending) =>
			pending.RequestId > 0 && claim.Player == player && !claim.ActorId.HasValue && claim.RequestId == pending.RequestId;

		bool PendingReservationUsable(ExpansionRegistry registry, PendingExpansion pending) =>
			registry.Claims.TryGetValue((player, pending.Cell()), out var claim) && OwnPendingClaim(claim, pending)
			&& claim.Expires > world.WorldTick && !ConflictingAllyClaim(registry, pending.Cell())
			&& LongMcvSiteAvailable(pending.Cell());

		void ReleasePendingClaim(ExpansionRegistry registry, PendingExpansion pending)
		{
			if (registry.Claims.TryGetValue((player, pending.Cell()), out var claim) && OwnPendingClaim(claim, pending))
				registry.Claims.Remove((player, pending.Cell()));
		}

		void ReleaseActorClaim(ExpansionRegistry registry, CPos site, uint actorId)
		{
			if (registry.Claims.TryGetValue((player, site), out var claim) && claim.Player == player && claim.ActorId == actorId)
				registry.Claims.Remove((player, site));
		}

		bool TryAllocateExpansionRequestId(out long id)
		{
			id = 0;
			if (nextExpansionRequestId <= 0 || nextExpansionRequestId == long.MaxValue)
				return false;

			id = nextExpansionRequestId++;
			return true;
		}

		IEnumerable<CPos> UnboundClaimSites(ExpansionRegistry registry) =>
			registry.Claims.Where(kv => kv.Key.Owner == player && AvailableUnboundClaim(kv.Value)
					&& !expansionMcvSites.ContainsValue(kv.Key.Site) && !ConflictingAllyClaim(registry, kv.Key.Site)
					&& LongMcvSiteAvailable(kv.Key.Site))
				.Select(kv => kv.Key.Site).OrderBy(c => c.X).ThenBy(c => c.Y);

		bool TrySelectExpansionRequest(out CPos site, out ExpansionClaim selected)
		{
			var registry = ExpansionClaims;
			foreach (var candidate in UnboundClaimSites(registry))
			{
				// EXPAND-FIX-01 (Sol HOLD on be98ad48): UnboundClaimSites ranks on the snapshot; the site is admitted (an MCV ordered for it) or re-bound (a pending request moved onto it) only on the fresh local check,
				// run here, directly before the caller's TryAllocateExpansionRequestId / RequestUnitProduction or claim write. A refused site is skipped: its claim is left exactly as it was, and with no site left the
				// caller orders nothing.
				if (!TeamSiteFresh(candidate))
					continue;

				site = candidate;
				selected = registry.Claims[(player, site)];
				return true;
			}

			site = default;
			selected = default;
			return false;
		}

		bool HasLiveConstructionYard()
		{
			foreach (var actor in world.ActorsHavingTrait<GivesBuildableArea>())
				if (actor.Owner == player && actor.IsInWorld && !actor.IsDead && constructionYardTypes.Contains(actor.Info.Name))
					return true;

			return false;
		}

		CPos[] RankExpansionSites(ExpansionRegistry registry, List<CPos> anchors)
		{
			var enemyBases = world.ActorsHavingTrait<GivesBuildableArea>()
				.Where(a => a.Owner.RelationshipWith(player) == PlayerRelationship.Enemy
					&& a.IsInWorld && !a.IsDead && a.CanBeViewedByPlayer(player))
				.Select(a => a.Location).ToArray();
			var resourceInfo = world.WorldActor.TraitOrDefault<IResourceLayer>()?.Info;
			var resourceValues = player.PlayerActor.Info.TraitInfoOrDefault<PlayerResourcesInfo>()?.ResourceValues;
			var authoredValues = new Dictionary<byte, int>();
			if (resourceInfo != null && resourceValues != null)
				foreach (var (type, value) in resourceValues)
					if (resourceInfo.TryGetResourceIndex(type, out var index))
						authoredValues[index] = Math.Max(authoredValues.GetValueOrDefault(index), value);

			var mapScale = Math.Max(1, MapDiagonalCells());
			var rankedAnchors = anchors.OrderBy(c => c.X).ThenBy(c => c.Y).ToArray();
			var ranked = PublicExpansionAtlas().Where(s => LongMcvSiteAvailable(s.Center)
					&& !Claimed(s.Center, anchors, Info.ClaimRadiusCells) && !registry.ClaimedByAlly(player, s.Center))
				.Select(s => (Site: s, Score: s.Cells.Sum(c => (long)authoredValues.GetValueOrDefault(world.Map.Resources[c].Type)) * Info.TeamExpandStockWeight
					+ (long)s.Spreaders * Info.TeamExpandRegrowthWeight
					- (long)NearestOwnBuildingDistance(s.Center) * Info.TeamExpandDistanceWeight * 100 / mapScale
					- (long)NearestExpansionAnchorDistance(s.Center, anchors) * Info.TeamExpandAnchorDistanceWeight * 100 / mapScale
					- (enemyBases.Length == 0 ? 0 : (long)Math.Max(0, Info.ClaimRadiusCells - NearestExpansionAnchorDistance(s.Center, enemyBases))
						* Info.TeamExpandEnemyProximityWeight)
					- (long)ExpansionApproachThreat(s.Center, rankedAnchors) * Info.TeamExpandThreatWeight
					- (long)threatProviders.MergedThreatAt(s.Center) * Info.TeamExpandContestedWeight))
				.OrderByDescending(s => s.Score).ThenBy(s => s.Site.Center.X).ThenBy(s => s.Site.Center.Y)
				.Select(s => s.Site.Center).ToList();

			// TEAMCLAIM-HALF-01 B1: with the switch on, the enemy half is dropped from the ranked bids while an own-side site is ranked. Bids, replacements and binding then follow the same tier.
			if (TeamClaimHalfOn && McvSafeBegin() is McvSafeContext tierCtx && ranked.Any(c => !McvSafeCellInEnemyHalf(tierCtx, c, -1)))
				ranked = ranked.Where(c => !McvSafeCellInEnemyHalf(tierCtx, c, -1)).ToList();

			return ranked.Take(Info.TeamExpandBidSites).ToArray();
		}

		int ExpansionApproachThreat(CPos site, CPos[] anchors)
		{
			if (anchors.Length == 0)
				return 0;

			var nearest = anchors.MinBy(c => (c - site).LengthSquared);
			// A bounded corridor proxy based only on the fog-filtered threat cache.
			var early = new CPos((3 * nearest.X + site.X) / 4, (3 * nearest.Y + site.Y) / 4);
			var late = new CPos((nearest.X + 3 * site.X) / 4, (nearest.Y + 3 * site.Y) / 4);
			return Math.Max(threatProviders.MergedThreatAt(early), threatProviders.MergedThreatAt(late));
		}

		void CommitExpansionRequest(string mcvType, CPos site, ExpansionClaim selected, long requestId)
		{
			var registry = ExpansionClaims;
			var pending = new PendingExpansion(site.X, site.Y, world.WorldTick, mcvType, RequestId: requestId);
			// A request observer may have invalidated the selected claim. Keep the intent, but do not steal a replacement.
			if (registry.Claims.TryGetValue((player, site), out var claim) && claim == selected
				&& AvailableUnboundClaim(claim) && !ConflictingAllyClaim(registry, site) && LongMcvSiteAvailable(site))
				registry.Claims[(player, site)] = claim with { RequestId = requestId };

			expansionPending.Add(pending);
		}

		void INotifyOtherProduction.UnitProducedByOther(Actor self, Actor producer, Actor produced, string productionType, TypeDictionary init)
		{
			if (world.IsLoadingGameSave || expansionPending.Count == 0 || produced.Owner != player || producer.Owner != player
				|| expansionMcvSites.ContainsKey(produced.ActorID))
				return;

			var index = ExpansionRequestBinder.Match(expansionPending, produced.Info.Name, producer.ActorID, HasLiveConstructionYard());
			if (index < 0)
				return;

			var pending = expansionPending[index];
			var site = pending.Cell();
			expansionPending.RemoveAt(index);
			var registry = ExpansionClaims;
			// EXPAND-FIX-01 (Sonnet HOLD point 1): the bind also needs the fresh local check; a refused bind takes the demote path (retry hint, no claim).
			if (PendingReservationUsable(registry, pending) && TeamSiteAdmissible(site))
			{
				var claim = registry.Claims[(player, site)];
				registry.Claims[(player, site)] = claim with { ActorId = produced.ActorID, RequestId = 0 };
				expansionMcvSites[produced.ActorID] = site;
				expansionMcvRecoveryHints.Remove(produced.ActorID);
			}
			else
			{
				ReleasePendingClaim(registry, pending);
				// The site is only a retry hint: it must not reserve a crawl or another MCV destination.
				expansionMcvRecoveryHints[produced.ActorID] = site;
			}
		}

		List<MiniYamlNode> IGameSaveTraitData.IssueTraitData(Actor self)
		{
			// Any of the three switches keeps estimator state, so any of them saves it (the forecast window must not be lost when claims are off).
			var crawlSave = SaveCrawlLookahead();
			var nodes = new List<MiniYamlNode>();
#if CAMEO_DEV_LOGGING
			if (self.TraitOrDefault<LearnAllBotModule>()?.SavePin is string pin)
				nodes.Add(new MiniYamlNode(LearnGenerationDev.SaveKey, pin));
#endif
			if (crawlSave != null)
				nodes.Add(new MiniYamlNode(CrawlLookaheadSaveKey, crawlSave));

			// EXPAND-FIX-01 F3: the MCV leases (actor and site) travel with the save even when the team expansion is off; the claim they publish is derived and rebuilt at the load (RestoreMcvLeases).
			var leaseSave = SavedLeases();
			if (leaseSave.Count > 0)
				nodes.Add(new MiniYamlNode(McvLeaseSave.Key, McvLeaseSave.Encode(leaseSave)));

			if (!ExpansionAtlasOn)
				return nodes.Count == 0 ? null : nodes;

			var registry = ExpansionClaims;
			var claims = registry.Claims.Where(kv => kv.Key.Owner == player && !kv.Value.Lease)
				.OrderBy(kv => kv.Key.Site.X).ThenBy(kv => kv.Key.Site.Y)
				.Select(kv => new SavedClaim(kv.Key.Site.X, kv.Key.Site.Y, kv.Value.Expires, kv.Value.ActorId, kv.Value.RequestId)).ToArray();
			var mcvs = expansionMcvSites.OrderBy(kv => kv.Key)
				.Select(kv => new SavedMcv(kv.Key, new SavedCell(kv.Value.X, kv.Value.Y))).ToArray();
			var recoveryHints = expansionMcvRecoveryHints.OrderBy(kv => kv.Key)
				.Select(kv => new SavedMcv(kv.Key, new SavedCell(kv.Value.X, kv.Value.Y))).ToArray();
			registry.Bids.TryGetValue(player, out var bid);
			var state = new SavedExpansion(ExpansionSaveVersion, registry.Epoch, claims, mcvs, SaveCells(expansionBidSites),
				bid.Deadline, bid.Limit, expansionPending.ToArray(), expansionForecastTick, expansionDeadline, expansionPreviousStock,
				SaveCells(expansionObservedCells.OrderBy(c => c.X).ThenBy(c => c.Y)), nextExpansionRequestId, recoveryHints);
			nodes.Add(new MiniYamlNode(ExpansionSaveKey, ExpansionSave.Encode(state)));
			return nodes;
		}

		static SavedCell[] SaveCells(IEnumerable<CPos> cells) => cells.Select(c => new SavedCell(c.X, c.Y)).ToArray();

		void IGameSaveTraitData.ResolveTraitData(Actor self, MiniYaml data)
		{
			if (world.IsReplay)
				return;
#if CAMEO_DEV_LOGGING
			if (data.NodeWithKeyOrDefault(LearnGenerationDev.SaveKey) is MiniYamlNode saved)
				LearnAllBotModule.SupplyPin(self, saved.Value.Value);
#endif

			if (CrawlFieldLookaheadOn && data.NodeWithKeyOrDefault(CrawlLookaheadSaveKey) is MiniYamlNode crawlNode)
				pendingCrawlLookaheadSave = CrawlLookaheadSave.Decode(crawlNode.Value.Value);

			ResolveExpansionState(data);

			// EXPAND-FIX-01 F3: after the team-expansion claims above, so a restored lease never replaces a claim restored there; the lease claims are published before the first bot tick of the loaded game.
			if (data.NodeWithKeyOrDefault(McvLeaseSave.Key) is MiniYamlNode leaseNode)
				RestoreMcvLeases(McvLeaseSave.Decode(leaseNode.Value.Value));
		}

		void ResolveExpansionState(MiniYaml data)
		{
			if (!ExpansionAtlasOn || data.NodeWithKeyOrDefault(ExpansionSaveKey) is not MiniYamlNode node)
				return;

			// A damaged or other-version text restores nothing: the planner starts clean and re-claims.
			var state = ExpansionSave.Decode(node.Value.Value);
			if (state == null)
				return;

			var registry = ExpansionClaims;

			// The claim generation (epoch) is shared by every planner of the world: never move it backwards.
			registry.Epoch = Math.Max(registry.Epoch, state.Epoch);
			expansionBidSites = state.BidSites.Select(c => c.ToCell()).ToArray();
			if (state.BidLimit > 0)
				registry.Bids[player] = new ExpansionBid(player, state.BidDeadline, state.BidLimit, expansionBidSites);

			foreach (var claim in state.Claims)
				registry.Claims[(player, new CPos(claim.X, claim.Y))] = new ExpansionClaim(player, claim.Expires, claim.ActorId, claim.RequestId);

			ExpansionSave.RestoreMcvSiteMappings(state, expansionMcvSites, expansionMcvRecoveryHints);

			expansionPending.Clear();
			nextExpansionRequestId = state.Version == 2 ? 1 : state.NextRequestId;
			foreach (var pending in state.Pending)
			{
				if (state.Version == 2 && TryAllocateExpansionRequestId(out var id))
					expansionPending.Add(pending with { RequestId = id });
				else
					expansionPending.Add(pending);
			}
			expansionForecastTick = state.ForecastTick;
			expansionDeadline = state.Deadline;
			expansionPreviousStock = state.Stock;
			expansionObservedCells.Clear();
			expansionObservedCells.UnionWith(state.Observed.Select(c => c.ToCell()));
		}

		CPos? TeamClaimedMcvSite(Actor mcv, out bool tracked)
		{
			tracked = false;
			if (mcv == null)
				return null;

			var hasActiveSite = expansionMcvSites.TryGetValue(mcv.ActorID, out var site);
			var hasRecoveryHint = expansionMcvRecoveryHints.TryGetValue(mcv.ActorID, out var hint);
			if (!hasActiveSite && !hasRecoveryHint)
				return null;

			tracked = true;
			if (!IsLiveOwnedExpansionMcv(mcv))
			{
				expansionMcvSites.Remove(mcv.ActorID);
				expansionMcvRecoveryHints.Remove(mcv.ActorID);
				if (hasActiveSite)
					ReleaseActorClaim(ExpansionClaims, site, mcv.ActorID);
				tracked = false;
				return null;
			}

			var registry = ExpansionClaims;
			var now = world.WorldTick;
			registry.Advance(world, now);
			if (hasActiveSite && registry.Claims.TryGetValue((player, site), out var claim) && claim.Player == player
				&& claim.ActorId == mcv.ActorID && !ConflictingAllyClaim(registry, site) && TeamExpandSiteLegal(mcv, site)
					// EXPAND-FIX-01 (Sonnet HOLD point 1): an MCV keeps its team site only while the fresh local check still clears it (the asking MCV is not its own competitor).
					&& (!McvAllyExclusionOn || ExpandFixPolicy.RetainOnFreshCheck(assetIndexSeeded, RetentionSiteClear(site, mcv.ActorID))))
				return site;

			// If an active site became invalid, demote it to a non-reserving retry hint before searching.
			// A failed search keeps the hint so later replans can retry without vetoing other destinations.
			if (hasActiveSite)
			{
				expansionMcvSites.Remove(mcv.ActorID);
				ReleaseActorClaim(registry, site, mcv.ActorID);
				if (!hasRecoveryHint)
				{
					hint = site;
					expansionMcvRecoveryHints[mcv.ActorID] = hint;
					hasRecoveryHint = true;
				}
			}

			// TEAMCLAIM-HALF-01: the enemy-half tier on this path (TeamExpandSiteLegal does not run Eligible, so the RequestMcv refusal never reaches here).
			var enemyHalfAllowed = false;
			McvSafeContext halfCtx = null;
			bool halfRefused = false;
			bool TryAcquire(CPos candidate)
			{
				var candidateClaim = default(ExpansionClaim);
				var ownClaim = registry.Claims.TryGetValue((player, candidate), out candidateClaim)
					&& AvailableUnboundClaim(candidateClaim);
				var noConflictingAlly = !ConflictingAllyClaim(registry, candidate);
				var noConflictingClaim = ownClaim || !registry.ClaimedByAlly(player, candidate)
					&& !registry.Claims.ContainsKey((player, candidate));
				if (!ExpansionMcvRecoveryPolicy.MayAcquireSite(TeamExpandSiteLegal(mcv, candidate), noConflictingClaim, noConflictingAlly))
					return false;

				// TEAMCLAIM-HALF-01: refused while enemyHalfAllowed is false (pass 0); a refusal writes nothing and the next candidate is tried. DEV log: one line per refusal.
				if (TeamClaimHalfOn && !enemyHalfAllowed && (halfCtx ??= McvSafeBegin()) != null && McvSafeCellInEnemyHalf(halfCtx, candidate, -1))
				{
					halfRefused = true;
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"AI ({player.ClientIndex}): TC-HALF team claim refused enemy-half site {candidate} for {mcv.Info.Name} {mcv.ActorID} at {mcv.Location}, tick {now}");
#endif
					return false;
				}

				// The same fresh local check before this claim write (the site was judged on the snapshot above); the asking MCV is not a competitor of itself. A refusal writes nothing and the next candidate is tried.
				if (McvAllyExclusionOn && !AcquireSiteClear(candidate, mcv.ActorID))
					return false;

				if (ownClaim)
					registry.Claims[(player, candidate)] = candidateClaim with { ActorId = mcv.ActorID, RequestId = 0 };
				else if (!registry.Claims.TryAdd((player, candidate), new ExpansionClaim(player, now, mcv.ActorID)))
					return false;

				expansionMcvSites[mcv.ActorID] = candidate;
				expansionMcvRecoveryHints.Remove(mcv.ActorID);
				return true;
			}

			// TEAMCLAIM-HALF-01 (switch TeamClaimEnemyHalf): pass 0 refuses the enemy half while the own side has a candidate; pass 1 (switch on only) offers it.
			var anchors = TeamExpansionAnchors();
			CPos[] ranked = null;
			for (var pass = 0; pass < 2; pass++)
			{
				if (pass == 1 && !(TeamClaimHalfOn && halfRefused))
					break;

				enemyHalfAllowed = pass == 1;

				if (hasRecoveryHint && TryAcquire(hint))
					return hint;

				// Prefer another active claim in this epoch before falling back near an allied base.
				foreach (var alternate in UnboundClaimSites(registry).Where(c => !hasRecoveryHint || c != hint)
					.OrderBy(c => (c - mcv.Location).LengthSquared).ThenBy(c => c.X).ThenBy(c => c.Y))
				{
					if (TryAcquire(alternate))
						return alternate;
				}

				// Re-rank with current anchors and observations before giving up the team lease.
				ranked ??= RankExpansionSites(registry, anchors);
				foreach (var candidate in ranked)
				{
					if ((hasRecoveryHint && candidate == hint) || Claimed(candidate, anchors, Info.ClaimRadiusCells))
						continue;

					if (TryAcquire(candidate))
						return candidate;
				}
			}

			// Never return another player's claimed site. Prefer an accessible anchor on lease loss.
			foreach (var anchor in anchors.OrderBy(c => (c - mcv.Location).LengthSquared).ThenBy(c => c.X).ThenBy(c => c.Y))
				if (!registry.ClaimedByAlly(player, anchor) && TeamExpandSiteLegal(mcv, anchor))
					return anchor;

			TeamExpandFallback(mcv);
			return null;
		}

		void RevalidatePendingExpansionSites(ExpansionRegistry registry)
		{
			var anchors = TeamExpansionAnchors();
			for (var i = 0; i < expansionPending.Count; i++)
			{
				var pending = expansionPending[i];
				if (PendingReservationUsable(registry, pending))
					continue;

				ReleasePendingClaim(registry, pending);
				if (pending.RequestId <= 0)
					continue;

				// Reuse a genuinely available own claim first, then acquire a freshly ranked free site.
				if (TrySelectExpansionRequest(out var site, out var selected))
				{
					registry.Claims[(player, site)] = selected with { RequestId = pending.RequestId };
					expansionPending[i] = pending with { X = site.X, Y = site.Y };
					continue;
				}

				foreach (var replacement in RankExpansionSites(registry, anchors))
				{
					var expires = (int)Math.Min(int.MaxValue, (long)world.WorldTick + 8 * TeamExpandEpochTicks);
					// The replacement was ranked on the snapshot: the fresh local check runs immediately before the claim write, and a refused site is skipped with nothing written.
					if (expires <= world.WorldTick || !LongMcvSiteAvailable(replacement) || registry.ClaimedByAlly(player, replacement)
						|| !TeamSiteFresh(replacement)
						|| !registry.Claims.TryAdd((player, replacement), new ExpansionClaim(player, expires, RequestId: pending.RequestId)))
						continue;

					expansionPending[i] = pending with { X = replacement.X, Y = replacement.Y };
					break;
				}
			}
		}

		void RevalidatePendingExpansionSites()
		{
			if (!HasLiveConstructionYard())
				return;

			var registry = ExpansionClaims;
			registry.Advance(world, world.WorldTick);
			RevalidatePendingExpansionSites(registry);
		}

		static int NearestExpansionAnchorDistance(CPos site, IReadOnlyList<CPos> anchors)
		{
			var distance = int.MaxValue;
			foreach (var anchor in anchors)
				distance = Math.Min(distance, (anchor - site).Length);

			return distance == int.MaxValue ? 0 : distance;
		}

		long TeamExpansionLead(CPos site) =>
			(long)Math.Max(0, Info.TeamExpandMcvBuildTicks) + Math.Max(0, Info.TeamExpandDeployTicks)
			+ Math.Max(0, Info.TeamExpandRefineryBuildTicks) + Math.Max(0, Info.TeamExpandSafetyMarginTicks)
			+ (long)NearestOwnBuildingDistance(site) * Math.Max(0, Info.TeamExpandTravelTicksPerCell);

		List<CPos> TeamExpansionAnchors()
		{
			var anchors = new List<CPos>(ownYardCells);
			foreach (var actor in world.ActorsHavingTrait<GivesBuildableArea>())
				if (actor.Owner != player && actor.Owner.IsAlliedWith(player) && !actor.IsDead && actor.IsInWorld
					&& constructionYardTypes.Contains(actor.Info.Name) && actor.CanBeViewedByPlayer(player))
					anchors.Add(actor.Location);

			return anchors;
		}

		bool TeamExpandSiteLegal(Actor mcv, CPos site)
		{
			if (EvacuatedCenter(site) || YardFieldBlocked(mcv, site))
				return false;

			if (!LongMcvCenterEligible(site) || ActiveMcvSiteReserved(site, mcv.ActorID))
				return false;

			var locomotor = mcv.TraitOrDefault<Mobile>()?.Locomotor;
			return locomotor != null && pathFinder != null
				&& pathFinder.PathMightExistForLocomotorBlockedByImmovable(locomotor, mcv.Location, site)
				&& ScalingDeployCellExists(mcv, site);
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void TeamExpandFallback(Actor mcv)
		{
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
				Log.Write("debug", $"AI ({player.ClientIndex}): team_expand_fallback mcv {mcv.ActorID} tick {world.WorldTick}");
		}
	}
}
