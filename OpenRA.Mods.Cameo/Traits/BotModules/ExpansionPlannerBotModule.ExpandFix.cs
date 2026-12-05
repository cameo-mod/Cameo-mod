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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// EXPAND-FIX-01 (RCA EXPAND_RCA_CODE_01, playtest 2026-12-04): bots sent MCVs next to own or allied MCVs and yards, and into ground a crawl already covers.
	// F1 McvAllyAccess, F2 McvAllyExclusion, F3 McvLeasePublish, F4 McvFallbackGuard. Each has its own switch (off in code, armed in the generic yaml) and ablation row.
	// Every rule here reads own actors, allied actors the player can see right now, and values the planner already holds; it never reads an ally's orders or hidden state.
	public partial class ExpansionPlannerBotModule
	{
		/// <summary>How often the candidate allied actors are re-listed (ticks). Every actor in the list is re-checked for life, owner, alliance and visibility each tick it is read, so a stale list can only be late to ADD an asset, never keep a lost one.</summary>
		const int AlliedAssetsRefreshTicks = 25;

		/// <summary>Pure rules of EXPAND-FIX-01, free of world state so the tests can drive them.</summary>
		public static class ExpandFixPolicy
		{
			/// <summary>F1: the hops the long-MCV gate sees. The own measure, or the measure from the nearest allied yard when that is closer (distance &lt; 0 = no allied yard).</summary>
			public static int AccessHops(int ownHops, int alliedYardDistance, int reachCells, int stepCells) =>
				alliedYardDistance < 0 ? ownHops : Math.Min(ownHops, Hops(alliedYardDistance, reachCells, stepCells));

			/// <summary>The distance from <paramref name="center"/> to the nearest cell of <paramref name="cells"/>, -1 = none.</summary>
			public static int NearestDistance(CPos center, IReadOnlyList<CPos> cells)
			{
				var best = -1;
				if (cells == null)
					return best;

				foreach (var c in cells)
				{
					var d = (c - center).Length;
					if (best < 0 || d < best)
						best = d;
				}

				return best;
			}

			/// <summary>F2: the radius around an MCV site inside which a field is not an MCV target. ClaimRadiusCells as before, or the wider short crawl range with the row on.</summary>
			public static int ReservationRadius(bool exclusionOn, int claimRadiusCells, int shortRangeCells) =>
				exclusionOn ? Math.Max(claimRadiusCells, shortRangeCells) : claimRadiusCells;

			/// <summary>F2: a visible allied yard within <paramref name="yardRadius"/> or a visible allied refinery within <paramref name="refineryRadius"/> of the field centre takes the field.</summary>
			public static bool AllyExcluded(CPos center, IReadOnlyList<CPos> allyYards, IReadOnlyList<CPos> allyRefineries, int yardRadius, int refineryRadius)
			{
				var yard = NearestDistance(center, allyYards);
				if (yard >= 0 && (long)yard * yard <= (long)yardRadius * yardRadius)
					return true;

				var refinery = NearestDistance(center, allyRefineries);
				return refinery >= 0 && (long)refinery * refinery <= (long)refineryRadius * refineryRadius;
			}

			/// <summary>
			/// F1/F2/F3: an allied asset counts only while it is alive, in the world, owned by an ally (not by us) and visible to us right now. Checked each time the asset is read,
			/// so a hidden, destroyed, captured or de-allied asset stops governing a site at once.
			/// </summary>
			public static bool AlliedAssetCounts(bool dead, bool inWorld, bool ownedBySelf, bool ownedByAlly, bool visible) =>
				!dead && inWorld && !ownedBySelf && ownedByAlly && visible;

			/// <summary>F3: an own lease claim lives while its MCV is alive and owned by us and, when leases are tracked at all, the MCV still holds its lease.</summary>
			public static bool LeaseClaimLives(bool actorLiveAndOwned, bool leasesTracked, bool holdsLease) =>
				actorLiveAndOwned && (!leasesTracked || holdsLease);

			/// <summary>F4: the base fallback is only for an MCV with no lease and no own yard or other own MCV already at the base.</summary>
			public static bool FallbackAllowed(bool holdsLease, bool ownYardNearBase, bool otherOwnMcvNearBase) =>
				!holdsLease && !ownYardNearBase && !otherOwnMcvNearBase;
		}

		/// <summary>
		/// What one pass of the long-MCV gate reads, captured once per tick (the gate runs per field) and rebuilt from live, revalidated actors. Null = both rows off = the gate reads the own yards and
		/// ClaimRadiusCells exactly as before. PhysicalMcvs: the cell of every visible allied MCV and of every own MCV that holds no lease, whatever its orders (position only).
		/// </summary>
		sealed record McvExpandContext(IReadOnlyList<CPos> Anchors, IReadOnlyList<CPos> AllyYards, IReadOnlyList<CPos> AllyRefineries,
			IReadOnlyList<(uint Id, CPos Cell)> PhysicalMcvs, int ReservationRadius, bool AllyAccess, bool AllyExclusion);

		AblationLatch ablateMcvAllyAccess;
		AblationLatch ablateMcvAllyExclusion;
		AblationLatch ablateMcvLeasePublish;
		AblationLatch ablateMcvFallbackGuard;

		// F1 needs the lobby to allow building next to allied buildings (crawl_ally_anchor's own condition): otherwise an allied yard gives no access.
		bool McvAllyAccessOn => Info.McvAllyAccess && CrawlAllyAnchorOn && !ablateMcvAllyAccess.Off(player, AblationIds.McvAllyAccess);
		bool McvAllyExclusionOn => Info.McvAllyExclusion && !ablateMcvAllyExclusion.Off(player, AblationIds.McvAllyExclusion);
		bool McvLeasePublishOn => Info.McvLeasePublish && Info.DriveMcvSite && !ablateMcvLeasePublish.Off(player, AblationIds.McvLeasePublish);
		bool McvFallbackGuardOn => Info.McvFallbackGuard && !ablateMcvFallbackGuard.Off(player, AblationIds.McvFallbackGuard);

		int alliedAssetsTick = int.MinValue;
		Actor[] alliedYardActors = [];
		Actor[] alliedRefineryActors = [];
		Actor[] mcvActors = [];

		McvExpandContext expandContext;
		int expandContextTick = int.MinValue;

		// Re-lists the candidate actors every AlliedAssetsRefreshTicks: visible allied yards and refineries, and every MCV that is ours or a visible ally's. The lists are only candidates; ExpandContext re-checks each one.
		void RefreshAssetActors()
		{
			var now = world.WorldTick;
			if (alliedAssetsTick != int.MinValue && now - alliedAssetsTick < AlliedAssetsRefreshTicks)
				return;

			alliedAssetsTick = now;
			List<Actor> yards = null;
			foreach (var a in world.ActorsHavingTrait<GivesBuildableArea>())
				if (IsVisibleAlly(a) && constructionYardTypes.Contains(a.Info.Name))
					(yards ??= new List<Actor>()).Add(a);

			List<Actor> refineries = null;
			foreach (var a in world.ActorsHavingTrait<Refinery>())
				if (IsVisibleAlly(a))
					(refineries ??= new List<Actor>()).Add(a);

			List<Actor> mcvs = null;
			foreach (var a in world.ActorsHavingTrait<Transforms>())
				if (constructionMcvTypes.Contains(a.Info.Name) && a.Info.HasTraitInfo<MobileInfo>() && (a.Owner == player ? !a.IsDead && a.IsInWorld : IsVisibleAlly(a)))
					(mcvs ??= new List<Actor>()).Add(a);

			alliedYardActors = yards?.ToArray() ?? [];
			alliedRefineryActors = refineries?.ToArray() ?? [];
			mcvActors = mcvs?.ToArray() ?? [];
		}

		bool IsVisibleAlly(Actor a) => ExpandFixPolicy.AlliedAssetCounts(a.IsDead, a.IsInWorld, a.Owner == player,
			a.Owner != player && a.Owner.RelationshipWith(player) == PlayerRelationship.Ally, !a.IsDead && a.IsInWorld && a.CanBeViewedByPlayer(player));

		int McvShortCrawlRange() => CrawlFieldLookahead.ShortRange(CrawlMaxDistanceCells(), Info.ReachCells, Info.LinkStepCells, Info.McvMinHops);

		/// <summary>F2: the radius around an MCV site inside which a field is not an MCV target.</summary>
		int McvReservationRadius() => ExpandFixPolicy.ReservationRadius(McvAllyExclusionOn, Info.ClaimRadiusCells, McvAllyExclusionOn ? McvShortCrawlRange() : 0);

		// One context per tick: the gate runs per field and per MCV, and nothing it reads moves inside a tick. Every candidate actor is re-checked here (life, owner, alliance, visibility), so nothing cached governs a site after it is lost.
		McvExpandContext ExpandContext()
		{
			var now = world.WorldTick;
			if (expandContextTick == now)
				return expandContext;

			expandContextTick = now;
			var access = McvAllyAccessOn;
			var exclusion = McvAllyExclusionOn;
			if (!access && !exclusion)
				return expandContext = null;

			RefreshAssetActors();
			var yards = new List<CPos>(alliedYardActors.Length);
			foreach (var a in alliedYardActors)
				if (IsVisibleAlly(a))
					yards.Add(a.Location);

			var refineries = new List<CPos>(alliedRefineryActors.Length);
			foreach (var a in alliedRefineryActors)
				if (IsVisibleAlly(a))
					refineries.Add(a.Location);

			var physical = new List<(uint Id, CPos Cell)>(mcvActors.Length);
			if (exclusion)
				foreach (var a in mcvActors)
				{
					var own = a.Owner == player;
					if (own ? a.IsDead || !a.IsInWorld || mcvLeases.Holds(a.ActorID) || expansionMcvSites.ContainsKey(a.ActorID) : !IsVisibleAlly(a))
						continue;

					physical.Add((a.ActorID, a.Location));
				}

			IReadOnlyList<CPos> anchors = ownYardCells;
			if (access && yards.Count > 0)
				anchors = CrawlAnchors(ownYardCells, yards);

			return expandContext = new McvExpandContext(anchors, yards, refineries, physical,
				ExpandFixPolicy.ReservationRadius(exclusion, Info.ClaimRadiusCells, exclusion ? McvShortCrawlRange() : 0), access, exclusion);
		}

		// F3: the sites the allied planners hold, read from the team registry (the same claims the team expansion reads): allied claims, bound to a live MCV of the claim's owner or not yet bound.
		// Ownership is filtered before any actor lookup, so an enemy claim is never resolved through live actor state.
		CPos[] AlliedReservationCenters()
		{
			List<CPos> centers = null;
			foreach (var (key, claim) in ExpansionClaims.Claims)
			{
				if (key.Owner == player || !key.Owner.IsAlliedWith(player) || claim.Player != key.Owner || key.Owner.WinState != WinState.Undefined)
					continue;

				if (claim.ActorId is uint id)
				{
					var holder = world.GetActorById(id);
					if (holder == null || holder.IsDead || !holder.IsInWorld || holder.Owner != key.Owner)
						continue;
				}

				(centers ??= new List<CPos>()).Add(key.Site);
			}

			return centers?.ToArray() ?? [];
		}

		// F2: the cells of the MCVs standing around, except the one asking (position only: an MCV without a lease, ours or a visible ally's, reserves the ground it stands on).
		void AddPhysicalMcvCenters(List<CPos> centers, uint? exceptMcvId)
		{
			if (ExpandContext() is not { AllyExclusion: true } x)
				return;

			foreach (var (id, cell) in x.PhysicalMcvs)
				if (id != exceptMcvId)
					centers.Add(cell);
		}

		// F3: own lease claims, by MCV (the registry keeps the claim; this map says which claims this planner published).
		readonly Dictionary<uint, CPos> leaseClaimSites = new();

		// F3, at the hand-out: the site is published as an actor-bound claim in the team registry in the same step that grants it, after being revalidated against what the allies hold right now
		// (their claims and the MCVs standing near the site). The first hand-out of a tick wins, in the sim's fixed bot order; the other bot is refused and takes its next field. False = refused.
		bool TryPublishLeaseClaim(Actor mcv, CPos site)
		{
			if (!McvLeasePublishOn)
				return true;

			var taken = new List<CPos>(AlliedReservationCenters());
			if (ExpandContext() is { } x)
				foreach (var (id, cell) in x.PhysicalMcvs)
					if (id != mcv.ActorID)
						taken.Add(cell);

			if (TakenByMcvSite(site, taken, McvReservationRadius()))
			{
#if CAMEO_DEV_LOGGING
				Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} EXPAND-FIX F3 hand-out of MCV {mcv.ActorID} to {site} refused: an ally holds or stands within {McvReservationRadius()} cells at tick {world.WorldTick}");
#endif
				return false;
			}

			var registry = ExpansionClaims;
			if (leaseClaimSites.TryGetValue(mcv.ActorID, out var held) && held == site)
				return true;

			ReleaseLeaseClaim(mcv.ActorID);

			// An own team-expansion claim already sits on this exact site: it reserves it, and it is not ours to replace.
			if (registry.Claims.ContainsKey((player, site)))
				return true;

			registry.Claims[(player, site)] = new ExpansionClaim(player, world.WorldTick, mcv.ActorID, 0, Lease: true);
			leaseClaimSites[mcv.ActorID] = site;
#if CAMEO_DEV_LOGGING
			Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} EXPAND-FIX F3 MCV {mcv.ActorID} claimed {site} in the team registry at tick {world.WorldTick}");
#endif
			return true;
		}

		void ReleaseLeaseClaim(uint actorId)
		{
			if (!leaseClaimSites.Remove(actorId, out var site))
				return;

			var registry = ExpansionClaims;
			if (registry.Claims.TryGetValue((player, site), out var claim) && claim.Lease && claim.ActorId == actorId)
				registry.Claims.Remove((player, site));
		}

		// F3: every replan, a lease claim whose MCV is gone, changed owner or gave its lease up is released (a dead or deployed MCV also drops out at the registry's own liveness check and at every read).
		void SweepLeaseClaims()
		{
			if (leaseClaimSites.Count == 0)
				return;

			foreach (var id in new List<uint>(leaseClaimSites.Keys))
			{
				var a = world.GetActorById(id);
				var live = a != null && !a.IsDead && a.IsInWorld && a.Owner == player;
				if (!McvLeasePublishOn || !ExpandFixPolicy.LeaseClaimLives(live, Info.FieldCoverage, mcvLeases.Holds(id)))
					ReleaseLeaseClaim(id);
			}
		}

		// F4: the safe-path fallback deploys an MCV at the main base only when that adds a yard where there is none near: no lease, no own yard and no other own MCV within the radius of the base.
		bool McvFallbackAllowed(Actor mcv)
		{
			var origin = baseCenter.Value;
			var radius = Math.Max(1, Info.McvFallbackBaseRadiusCells);
			var holdsLease = mcvLeases.Holds(mcv.ActorID) || leaseClaimSites.ContainsKey(mcv.ActorID);
			var yardNear = false;
			foreach (var y in ownYardCells)
				if ((y - origin).Length <= radius)
				{
					yardNear = true;
					break;
				}

			var mcvNear = false;
			foreach (var a in world.ActorsHavingTrait<Transforms>())
				if (a != mcv && a.Owner == player && a.IsInWorld && !a.IsDead && a.Info.HasTraitInfo<MobileInfo>()
					&& RoleOf(a.Info) != McvRole.BaseBuilding && (a.Location - origin).Length <= radius)
				{
					mcvNear = true;
					break;
				}

			var allowed = ExpandFixPolicy.FallbackAllowed(holdsLease, yardNear, mcvNear);
#if CAMEO_DEV_LOGGING
			if (!allowed)
				Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} EXPAND-FIX F4 MCV {mcv.ActorID} not sent to the base {origin}: lease {holdsLease}, own yard near {yardNear}, other own MCV near {mcvNear}, at tick {world.WorldTick}");
#endif
			return allowed;
		}

#if CAMEO_DEV_LOGGING
		readonly HashSet<(int Field, string Reason)> expandFixLogged = new();

		// A field's verdict is written once per reason (the gate runs every replan).
		void ExpandFixFieldLog(FieldScore field, string reason, string detail)
		{
			if (expandFixLogged.Add((field.Index, reason)))
				Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} EXPAND-FIX {reason} field {field.Index} at {field.Center}: {detail} at tick {world.WorldTick}");
		}
#endif
	}
}
