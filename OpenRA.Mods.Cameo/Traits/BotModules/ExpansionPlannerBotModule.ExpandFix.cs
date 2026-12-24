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
using System.Linq;
using System.Text.Json;
using OpenRA.Graphics;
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
		public enum LeaseClaimStep
		{
			Keep,
			Publish,
			ForeignHolds,
		}

		public enum LeaseSiteStep
		{
			/// <summary>No field has been scored yet (a lease restored by a load): the saved site is held and returned, the lease and its claim stay.</summary>
			HoldSavedSite,

			/// <summary>The saved site is still an eligible field: the lease stands and the hand-out goes on as before.</summary>
			Continue,

			/// <summary>Scores exist and the saved site is no longer eligible: the lease and its claim are released.</summary>
			Release,
		}

		/// <summary>
		/// YARD-REFRESH-01: the own construction yards as the add and remove events report them, in actor-id order (the order of the replan walk). Every change builds a NEW list
		/// object and bumps <see cref="Generation"/>, so a cache keyed on either one drops what it built from the old list. Pure: no world state, driven by the tests.
		/// </summary>
		public sealed class YardView
		{
			public int Generation { get; private set; }

			/// <summary>Never null; replaced (not mutated) on every change.</summary>
			public List<CPos> Cells { get; private set; } = [];

			/// <summary>Replaces the yards with <paramref name="yards"/> (live ones only; the caller filters). Always bumps the generation.</summary>
			public void Refresh(IEnumerable<(uint Id, CPos Cell)> yards)
			{
				var sorted = new List<(uint Id, CPos Cell)>(yards);
				sorted.Sort((a, b) => a.Id.CompareTo(b.Id));
				var cells = new List<CPos>(sorted.Count);
				foreach (var y in sorted)
					cells.Add(y.Cell);

				Cells = cells;
				Generation++;
			}
		}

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

			/// <summary>F3: an allied claim reserves its site while it is bound to a live MCV of its owner, or, unbound (a request or an open claim), until it expires.</summary>
			public static bool AlliedClaimCounts(bool bound, bool holderLiveAndOwned, int expires, int now) =>
				bound ? holderLiveAndOwned : expires > now;

			/// <summary>
			/// F3, at a hand-out: Keep = the claim is in the registry and bound to this MCV (nothing to do). ForeignHolds = another claim of ours already sits on the site (not ours to replace).
			/// Publish = anything else, including a record that says "published" while the registry has lost the claim (a load, a cleanup): it is rebuilt now, before another planner can decide on the site.
			/// </summary>
			public static LeaseClaimStep NextLeaseClaimStep(bool recordMatchesSite, bool ownLeaseClaimOnSite, bool anyClaimOnSite)
			{
				if (recordMatchesSite && ownLeaseClaimOnSite)
					return LeaseClaimStep.Keep;

				return anyClaimOnSite && !ownLeaseClaimOnSite ? LeaseClaimStep.ForeignHolds : LeaseClaimStep.Publish;
			}

			/// <summary>
			/// R_EXPAND_FIX_05 finding 2: what a leased MCV's site check does. Before the first replan has scored the fields (<paramref name="scoresBuilt"/> false: only a lease restored by a load can exist then) the saved site is held;
			/// once scores exist the lease stands while its site is still an eligible field and is released when it is not.
			/// </summary>
			public static LeaseSiteStep LeaseSiteStepFor(bool scoresBuilt, bool siteStillEligible) =>
				!scoresBuilt ? LeaseSiteStep.HoldSavedSite : siteStillEligible ? LeaseSiteStep.Continue : LeaseSiteStep.Release;

			/// <summary>
			/// A registry claim reserves its site against the MCV that asks, unless the claim is bound to that very MCV (its own lease or team-expansion claim is not a competitor of it).
			/// An unbound claim, or one bound to another MCV, still reserves.
			/// </summary>
			public static bool ClaimReservesAgainst(uint? claimActorId, uint? askingMcvId) =>
				!(askingMcvId.HasValue && claimActorId == askingMcvId);

			/// <summary>F3: an own lease claim lives while its MCV is alive and owned by us and, when leases are tracked at all, the MCV still holds its lease.</summary>
			public static bool LeaseClaimLives(bool actorLiveAndOwned, bool leasesTracked, bool holdsLease) =>
				actorLiveAndOwned && (!leasesTracked || holdsLease);

			/// <summary>
			/// F4 (USER ruling 12-05): the safe-path base fallback deploys an MCV at the base ONLY when the player has no construction yard at all (the MCV is then the last-yard recovery). With any yard, remote or not,
			/// there is no base deploy: the MCV waits or takes the next field, strategic targets included.
			/// </summary>
			public static bool FallbackAllowed(bool ownsAnyConstructionYard) => !ownsAnyConstructionYard;

			/// <summary>EXPAND-FIX-01 (Workhorse HOLD B1): a bid site is admitted only by its bidder's own fresh gate; a bidder with no registered gate is refused (fail closed).</summary>
			public static bool AdmitFor<TKey>(IReadOnlyDictionary<TKey, Func<CPos, bool>> admitters, TKey bidder, CPos site) =>
				admitters.TryGetValue(bidder, out var admit) && admit(site);

			/// <summary>EXPAND-FIX-01 (Workhorse HOLD B2): an active team site is kept when its fresh check cannot be read (index unseeded = deferred); only a proven refusal demotes it.</summary>
			public static bool RetainOnFreshCheck(bool indexSeeded, bool siteClear) => !indexSeeded || siteClear;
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

		// YARD-REFRESH-01 (row yard_refresh): an own yard that appears, is lost, is captured or transforms refreshes ownYardCells and the ExpandContext generation (snapshotSerial) at once.
		AblationLatch ablateYardRefresh;
		bool YardRefreshOn => Info.YardRefresh && !ablateYardRefresh.Off(player, AblationIds.YardRefresh);
		readonly YardView yardView = new();
		int yardRefreshes;
		bool yardViewSynced;

		/// <summary>How many own-yard events refreshed the list (for the tests and the decision log).</summary>
		public int YardRefreshes => yardRefreshes;

		// EXPAND-FIX-01 F7 (TEXP-STOP-01, row crawl_link_stop): a field in reach ends its crawl link at once.
		AblationLatch ablateCrawlLinkStop;
		bool CrawlLinkStopOn => Info.CrawlLinkStop && !ablateCrawlLinkStop.Off(player, AblationIds.CrawlLinkStop);

		McvExpandContext expandContext;
		int expandContextTick = int.MinValue;
		int expandContextSerial = -1;
		List<CPos> expandContextYards; // the own-yards list the cached context was built from (P0: anchors are that very list)

		// ALLIED ASSET INDEX + SNAPSHOT (USER ruling 12-05: alliances never change except once, in backstab mode, when the last team wins and disbands into a free-for-all; so no per-tick ally re-check and no per-tick world walk).
		// - INDEX: our own actors and the actors of our allies, kept from the world's add/remove events, with NO type read by the index itself. The ally-player set is built once, at world load (IWorldLoaded, the loading screen is outside
		//   the spike gates), and rebuilt only when BackstabGameMode raises INotifyAlliancesChanged. The seed at load walks the world once, owner test first. Cost of the index: ids are handed out in increasing order, so an add appends
		//   (binary search + insert at the end); a remove shifts only the entries after it, at most own+allied actors (about 10^3 four-byte ids, a memmove of a few KB); the prune runs once per game, at the alliance change.
		// - SNAPSHOT: what the rules read (visible allied yards/refineries, MCVs, our yards). It is kept current two ways, both bounded: (a) the ADD EVENT classifies the one new actor (O(1): a deploy or a production shows at once, no wait for
		//   a pass) and the REMOVE EVENT forgets it (the snapshot lists hold only yards, refineries and MCVs); (b) a CURSOR PASS re-reads the index SnapshotPageEntries entries per bot tick (then a rest of SnapshotRefreshTicks) and swaps in the
		//   finished pass as one piece, which picks up what was not visible at its add event. For every classification the order is ownership, life, VISIBILITY, and only then the type (an allied actor we cannot see is never classified).
		//   The snapshot feeds RANKING and the per-tick gate (the per-tick context) and the F4 yard count (our own actors are always visible, so that list is complete): a reader re-checks life, ownership and visibility on every entry it uses, so a
		//   destroyed, captured, hidden or de-allied actor stops counting at once. Its one gap is an allied actor that was not visible when it was classified and became visible since (no event marks that): it is missing until the next pass
		//   reaches it (at most about SnapshotRefreshTicks + the pass). That gap is harmless for ranking and fatal for a grant, so every GRANT (the MCV hand-out, TryPublishLeaseClaim) reads LOCAL EVIDENCE instead: the own and allied
		//   actors within the reservation radius of the site as the player sees them at that moment (LocalEvidence, a spatial query bounded by the local actor count, never the index). A refused hand-out releases nothing.
		// - CAPTURE / ANY OWNER CHANGE: Actor.Owner has an internal setter (engine/OpenRA.Game/Actor.cs), written only at construction and in Actor.ChangeOwnerSync, which removes an in-world actor from the world, sets the owner and adds it back
		//   (the standard capture, CaptureActor, goes through it). So every ownership change of an in-world actor fires ActorRemoved and then ActorAdded: the index and the snapshot forget it and classify it again under its new owner. An actor
		//   changed while it is not in the world is not in the index and is tested on its add. No other writer of Actor.Owner exists in the engine or the mods (checked 12-05); a future ownership path that bypasses ChangeOwnerSync would not be re-indexed.
		// - UNSUPPORTED: a player who becomes an ally after the game started (no shipped mode does that): their buildings are not added to the index.
		sealed class AccessSnapshot
		{
			public readonly List<Actor> AllyYards = new();
			public readonly List<Actor> AllyRefineries = new();

			/// <summary>Own and allied MCVs (the construction MCV types).</summary>
			public readonly List<Actor> Mcvs = new();
			public readonly List<Actor> OwnYards = new();

			/// <summary>Drops one actor from every list (it left the world, or changed owner and will be classified again).</summary>
			public void Forget(Actor a)
			{
				AllyYards.Remove(a);
				AllyRefineries.Remove(a);
				Mcvs.Remove(a);
				OwnYards.Remove(a);
			}
		}

		const int SnapshotPageEntries = 32;
		const int SnapshotRefreshTicks = 50;

		readonly AssetIndex<OpenRA.Player, Actor> assetIndex = new();
		readonly List<(uint Id, Actor Item)> snapshotPage = new();
		HashSet<OpenRA.Player> allyPlayers;
		bool assetIndexHooked;
		bool assetIndexSeeded;
		AccessSnapshot snapshot = new();
		AccessSnapshot building;
		uint buildFrom;
		bool snapshotStale = true;
		int snapshotBuiltTick;

		// Changes with every published snapshot and every alliance change: with the tick it keys the per-tick context, so nothing built before a change is served after it.
		int snapshotSerial;

		// Hooked only when a row that reads the index is armed in the yaml, so every other bot (and every other game mode) pays nothing.
		void HookAssetIndex(ExpansionPlannerBotModuleInfo info)
		{
			if (!(info.AllyHomeField || info.McvAllyAccess || info.McvAllyExclusion || info.McvLeasePublish || info.McvFallbackGuard || info.CrawlAllyAnchor || info.YardRefresh))
				return;

			assetIndexHooked = true;
			world.ActorAdded += AssetAdded;
			world.ActorRemoved += AssetRemoved;
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			UnloadDefenceCover();
			UnhookCoverageEpoch();
			UnhookRefineryTxn();
			UnhookRefineryFlush();
			ReleaseLoadWatch();
			if (!assetIndexHooked)
				return;

			world.ActorAdded -= AssetAdded;
			world.ActorRemoved -= AssetRemoved;
		}

		// Seeded at load, once: every later actor arrives through the add event.
		void IWorldLoaded.WorldLoaded(World w, WorldRenderer wr)
		{
#if CAMEO_DEV_LOGGING
			var loadStart = LoadCacheSpanDev.Begin();
#endif
			if (assetIndexHooked)
				SeedAssetIndex();

			LoadDefenceCover();
			WarmModelsAtLoad();
			PrewarmPlannerMethods();
#if CAMEO_DEV_LOGGING
			LoadCacheSpanDev.End(w, "expansion_warm_models", loadStart);
#endif
		}

		HashSet<OpenRA.Player> ComputeAllyPlayers()
		{
			var set = new HashSet<OpenRA.Player>();
			foreach (var p in world.Players)
				if (p != player && p.RelationshipWith(player) == PlayerRelationship.Ally)
					set.Add(p);

			return set;
		}

		// The one world walk, at load: the owner test only (no type, no visibility: nothing is classified here).
		void SeedAssetIndex()
		{
			assetIndex.Clear();
			allyPlayers = ComputeAllyPlayers();
			snapshot = new AccessSnapshot();
			foreach (var a in world.Actors)
			{
				var own = a.Owner == player;
				if (!own && !allyPlayers.Contains(a.Owner))
					continue;

				assetIndex.Add(a.ActorID, a.Owner, a);

				// Our own actors are classified here (they need no visibility check, and the F4 yard count must be right from the first tick); the allies' are left to the first cursor pass, when their visibility is known.
				if (own)
					Classify(a, snapshot);
			}

			assetIndexSeeded = true;
			snapshotStale = true;
		}

		// The index takes the actor on an ownership test alone (no type read); the one classification that follows is O(1) and keeps the snapshot the decisions read current (see the header comment).
		void AssetAdded(Actor a)
		{
			if (!assetIndexSeeded || !(a.Owner == player || allyPlayers.Contains(a.Owner)))
				return;

			assetIndex.Add(a.ActorID, a.Owner, a);
			Classify(a, snapshot);

			// YARD-REFRESH-01 (Y1): a captured actor keeps its id. A cursor pass already past that id never reaches it, so the pass in progress takes it now (the new snapshot would lack it until the next full pass).
			if (building != null && a.ActorID < buildFrom && YardRefreshOn)
				Classify(a, building);

			// YARD-REFRESH-01: Classify listed it among the own yards (the type is read there, after the ownership and life tests, not here).
			if (a.Owner == player && YardRefreshOn && snapshot.OwnYards.Contains(a))
				RefreshOwnYards();
		}

		void AssetRemoved(Actor a)
		{
			// Only an actor the index held can be in a snapshot list: an enemy or neutral actor leaving the world costs one dictionary miss.
			if (!assetIndexSeeded || !assetIndex.Remove(a.ActorID))
				return;

			// YARD-REFRESH-01: read before the Forget. A lost, captured or transformed own yard is a removal (a capture removes the actor, sets the owner, then adds it again).
			var wasOwnYard = YardRefreshOn && snapshot.OwnYards.Contains(a);

			snapshot.Forget(a);
			building?.Forget(a);

			if (wasOwnYard)
				RefreshOwnYards();
		}

		// YARD-REFRESH-01: rebuilds the planner's own-yard list from the snapshot's own yards (kept by the same events; own actors are always classified) and bumps the generation the ExpandContext cache is keyed on.
		// Runs only on an own yard event (a few per game), never per tick. The next replan walk writes the same set again.
		void RefreshOwnYards()
		{
			var live = new List<(uint Id, CPos Cell)>(snapshot.OwnYards.Count);
			foreach (var y in snapshot.OwnYards)
				if (!y.IsDead && y.IsInWorld && y.Owner == player)
					live.Add((y.ActorID, y.Location));

			yardView.Refresh(live);
			ownYardCells = yardView.Cells;

			// The snapshot serial is the generation the ExpandContext cache is keyed on with the tick: bumping it drops a context built from the old list at once, in this tick and later.
			snapshotSerial++;
			expandContextTick = int.MinValue;
			yardRefreshes++;
			yardViewSynced = true;
		}

		// YARD-REFRESH-01 (Y2b): DEV only. The replan walk rebuilds the yard list from the world; once the events have run, the event-kept list must be the same set. A difference is an anomaly for the post-game analysis.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void CheckYardRefresh(List<CPos> walk)
		{
			if (!YardRefreshOn || !yardViewSynced)
				return;

			var a = walk.OrderBy(c => c.X).ThenBy(c => c.Y).ToList();
			var b = yardView.Cells.OrderBy(c => c.X).ThenBy(c => c.Y).ToList();
			if (!a.SequenceEqual(b))
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
#endif
					Log.Write("debug", $"AI ({player.ClientIndex}): yard_refresh_mismatch tick {world.WorldTick} walk [{string.Join(";", a)}] events [{string.Join(";", b)}]");
		}

		// Ownership, life, visibility, and only then the type: an allied actor we cannot see is never classified. Own actors are always visible to us.
		void Classify(Actor a, AccessSnapshot into)
		{
			var own = a.Owner == player;
			if (a.IsDead || !a.IsInWorld)
				return;

			if (!own && !(allyPlayers.Contains(a.Owner) && a.CanBeViewedByPlayer(player)))
				return;

			// Past this line the actor is ours or a visible ally's: its type may be read.
			var name = a.Info.Name;
			if (constructionYardTypes.Contains(name))
				(own ? into.OwnYards : into.AllyYards).Add(a);

			if (constructionMcvTypes.Contains(name))
				into.Mcvs.Add(a);

			// MAIN-BUILDING-REFINERY-01: an ally's main building is in AllyYards and serves no field.
			if (!own && CountsAsFieldRefinery(a.Info))
				into.AllyRefineries.Add(a);
		}

		// Called every bot tick: one page of the cursor pass. When the pass reaches the end of the index it becomes the snapshot the rules read.
		void StepSnapshot()
		{
			if (!assetIndexSeeded)
				return;

			var now = world.WorldTick;
			if (building == null)
			{
				if (!snapshotStale && now - snapshotBuiltTick < SnapshotRefreshTicks)
					return;

				building = new AccessSnapshot();
				buildFrom = 0;
				snapshotStale = false;
			}

			snapshotPage.Clear();
			var n = assetIndex.Page(buildFrom, SnapshotPageEntries, snapshotPage);
			foreach (var (id, a) in snapshotPage)
			{
				Classify(a, building);
				buildFrom = id + 1;
			}

			if (n < SnapshotPageEntries)
			{
				snapshot = building;
				building = null;
				snapshotBuiltTick = now;
				snapshotSerial++;
			}
		}

		// Raised once by BackstabGameMode when the last team disbands, after the alliance masks changed. The ally set is rebuilt, the entries of players who are no longer allies leave the index, and everything derived from the old
		// alliances is dropped in the same call: the snapshot keeps only our own entries, a pass in progress is abandoned, and the per-tick context is re-keyed. Alliances only end there, so nothing is re-walked.
		void INotifyAlliancesChanged.AlliancesChanged()
		{
			if (!assetIndexSeeded)
				return;

			allyPlayers = ComputeAllyPlayers();
			assetIndex.Prune(owner => owner == player || allyPlayers.Contains(owner));

			var own = new AccessSnapshot();
			own.OwnYards.AddRange(snapshot.OwnYards);
			foreach (var m in snapshot.Mcvs)
				if (m.Owner == player)
					own.Mcvs.Add(m);

			snapshot = own;
			building = null;
			snapshotStale = true;
			snapshotSerial++;
			expandContext = null;
			expandContextTick = int.MinValue;
			expandContextSerial = -1;
			teamSiteRefusedUntil.Clear();
		}

		// An allied actor counts only while it is alive, in the world, owned by an ally (not by us) and visible to us right now.
		bool IsVisibleAlly(Actor a)
		{
			if (a.IsDead || !a.IsInWorld || a.Owner == player)
				return false;

			var ally = allyPlayers != null && allyPlayers.Contains(a.Owner);
			return ExpandFixPolicy.AlliedAssetCounts(false, true, false, ally, ally && a.CanBeViewedByPlayer(player));
		}

		// The cells of the visible allied construction yards and refineries of a snapshot; each entry is re-checked here.
		void ReadAlliedAssets(AccessSnapshot source, out List<CPos> yards, out List<CPos> refineries)
		{
			yards = new List<CPos>();
			foreach (var a in source.AllyYards)
				if (IsVisibleAlly(a))
					yards.Add(a.Location);

			refineries = new List<CPos>();
			foreach (var a in source.AllyRefineries)
				if (IsVisibleAlly(a))
					refineries.Add(a.Location);
		}

		// The position of every MCV that reserves the ground it stands on, whatever its orders: a visible allied MCV, or one of ours that holds no lease and no team-expansion site.
		List<(uint Id, CPos Cell)> ReadPhysicalMcvs(AccessSnapshot source)
		{
			var mcvs = new List<(uint Id, CPos Cell)>();
			foreach (var a in source.Mcvs)
			{
				var id = a.ActorID;
				var own = a.Owner == player;
				if (own ? a.IsDead || !a.IsInWorld || mcvLeases.Holds(id) || expansionMcvSites.ContainsKey(id) : !IsVisibleAlly(a))
					continue;

				mcvs.Add((id, a.Location));
			}

			return mcvs;
		}

		// F3 SAVE/LOAD: the lease claim is derived state and is not written, but the leases are: a game saved while an MCV travels to a site would otherwise load with the claim gone and the book empty, and
		// an ally's decision could take the site before this planner hands the MCV out again. A save keeps (MCV actor, site) of every live lease; a load puts the lease back in the book and publishes its claim in the
		// same call, before any bot ticks, so the claim stands before any planner decides. The field index is not kept (the fields are rebuilt after a load and their numbering is not stable): the lease comes back with
		// field -1, which every reader of the field index already treats as "none". The restored lease dies like any other: holder gone, stall, or an invalidated site (first replan / next hand-out).
		internal sealed record SavedLease(uint ActorId, int X, int Y);

		internal static class McvLeaseSave
		{
			public const string Key = "McvLeasesV1";

			/// <summary>The leases to save: those of the book plus any claim-only site this planner published, for MCVs the caller says are still live and ours.</summary>
			public static List<SavedLease> Collect(McvLeaseBook book, IEnumerable<KeyValuePair<uint, CPos>> claimSites, Func<uint, bool> liveAndOwned)
			{
				var saved = new List<SavedLease>();
				var seen = new HashSet<uint>();
				foreach (var id in book.Ids())
					if (liveAndOwned(id) && book.TryGet(id, out var lease) && seen.Add(id))
						saved.Add(new SavedLease(id, lease.Center.X, lease.Center.Y));

				foreach (var (id, site) in claimSites)
					if (liveAndOwned(id) && seen.Add(id))
						saved.Add(new SavedLease(id, site.X, site.Y));

				saved.Sort((a, b) => a.ActorId.CompareTo(b.ActorId));
				return saved;
			}

			public static string Encode(IReadOnlyCollection<SavedLease> leases)
			{
				var array = new SavedLease[leases.Count];
				var i = 0;
				foreach (var l in leases)
					array[i++] = l;

				return Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(array));
			}

			/// <summary>A damaged, foreign or empty text restores nothing (an empty array); it never throws.</summary>
			public static SavedLease[] Decode(string text)
			{
				if (string.IsNullOrEmpty(text))
					return [];

				try
				{
					var leases = JsonSerializer.Deserialize<SavedLease[]>(Convert.FromBase64String(text));
					if (leases == null)
						return [];

					var ids = new HashSet<uint>();
					foreach (var l in leases)
						if (l == null || !ids.Add(l.ActorId))
							return [];

					return leases;
				}
				catch (Exception e) when (e is FormatException or JsonException or NotSupportedException or ArgumentException)
				{
					return [];
				}
			}

			/// <summary>
			/// Puts the saved leases back: into the book when leases are tracked, and, when <paramref name="publish"/> is given, as a claim on each site that has none yet (<paramref name="siteHasClaim"/>: a claim restored
			/// from the team-expansion state, or any other, is never replaced). Returns how many leases were restored.
			/// </summary>
			public static int Restore(IReadOnlyList<SavedLease> saved, McvLeaseBook book, bool trackLeases, int tick, Func<CPos, bool> siteHasClaim, Action<uint, CPos> publish)
			{
				foreach (var l in saved)
				{
					var site = new CPos(l.X, l.Y);
					if (trackLeases)
						book.Grant(l.ActorId, -1, site, site, tick);

					if (publish != null && !siteHasClaim(site))
						publish(l.ActorId, site);
				}

				return saved.Count;
			}
		}

		List<SavedLease> SavedLeases() => McvLeaseSave.Collect(mcvLeases, leaseClaimSites, id =>
		{
			var a = world.GetActorById(id);
			return a != null && !a.IsDead && a.IsInWorld && a.Owner == player;
		});

		void RestoreMcvLeases(SavedLease[] saved)
		{
			if (saved.Length == 0 || !(Info.FieldCoverage || McvLeasePublishOn))
				return;

			var registry = ExpansionClaims;
			var now = world.WorldTick;
			Action<uint, CPos> publish = null;
			if (McvLeasePublishOn)
				publish = (id, site) =>
				{
					registry.Claims[(player, site)] = new ExpansionClaim(player, now, id, 0, Lease: true);
					leaseClaimSites[id] = site;
				};

			McvLeaseSave.Restore(saved, mcvLeases, Info.FieldCoverage, now, site => registry.Claims.ContainsKey((player, site)), publish);
		}

		// Every lease release goes through here, so the team claim published with the lease goes with it in the same step (invalidation, abort, stall, holder gone). The replan sweep stays as a safety net.
		void ReleaseMcvLease(uint actorId)
		{
			mcvLeases.Release(actorId);
			ReleaseLeaseClaim(actorId);

			// M2-d C1: the MCV's unit lease ends in the same call (a parting lease, C4), except inside that MCV's own armed ask, which holds it. Off = no entry.
			if (mcvIssuer.Count > 0 && mcvPlanCapture?.ActorID != actorId)
				EndMcvIssuerLease(actorId);
		}

		// TEAMCLAIM-HALF-01: an aborted MCV trip releases its team claim too. ReleaseLeaseClaim only removes lease claims, so a plain team claim
		// on the aborted site would otherwise outlive the trip until it expired.
		void ReleaseTeamClaimOnAbort(uint actorId)
		{
			if (!expansionMcvSites.Remove(actorId, out var site))
				return;

			var registry = ExpansionClaims;
			if (registry.Claims.TryGetValue((player, site), out var claim) && !claim.Lease && claim.ActorId == actorId)
				registry.Claims.Remove((player, site));
		}

		int McvShortCrawlRange() => CrawlFieldLookahead.ShortRange(CrawlMaxDistanceCells(), Info.ReachCells, Info.LinkStepCells, Info.McvMinHops);

		/// <summary>F2: the radius around an MCV site inside which a field is not an MCV target.</summary>
		int McvReservationRadius() => ExpandFixPolicy.ReservationRadius(McvAllyExclusionOn, Info.ClaimRadiusCells, McvAllyExclusionOn ? McvShortCrawlRange() : 0);

		// One context per tick and snapshot: the gate runs per field and per MCV. It is built from the current snapshot (ReadAlliedAssets re-checks life, ownership and visibility of every entry), and an alliance change
		// bumps the snapshot serial and clears the cache in the same call, so a context built from the old alliances is never served after it, in the same tick or later. The hand-out reads the present (TryPublishLeaseClaim).
		McvExpandContext ExpandContext()
		{
			var now = world.WorldTick;
			// P0: also keyed on the own-yards list object. The replan replaces ownYardCells with a new list; a context built earlier in that tick from the old list (empty before the first yard is seen) would hand out empty anchors next to a non-empty ownYardCells.
			if (!ReferenceEquals(expandContextYards, ownYardCells))
				expandContextTick = int.MinValue;

			if (expandContextTick == now && expandContextSerial == snapshotSerial)
				return expandContext;

			expandContextTick = now;
			expandContextYards = ownYardCells;
			expandContextSerial = snapshotSerial;
			var access = McvAllyAccessOn;
			var exclusion = McvAllyExclusionOn;
			if (!access && !exclusion)
				return expandContext = null;

			ReadAlliedAssets(snapshot, out var yards, out var refineries);
			var physical = exclusion ? ReadPhysicalMcvs(snapshot) : new List<(uint Id, CPos Cell)>();
			IReadOnlyList<CPos> anchors = ownYardCells;
			if (access && yards.Count > 0)
				{
						anchors = CrawlAnchors(ownYardCells, yards);
						RecordAllyAnchorsOnce(yards.Count);
					}

			return expandContext = new McvExpandContext(anchors, yards, refineries, physical,
				ExpandFixPolicy.ReservationRadius(exclusion, Info.ClaimRadiusCells, exclusion ? McvShortCrawlRange() : 0), access, exclusion);
		}

		// F3: the sites the allied planners hold, read from the team registry (the same claims the team expansion reads): allied claims, bound to a live MCV of the claim's owner, or unbound and not yet expired.
		// Ownership is filtered before any actor lookup, so an enemy claim is never resolved through live actor state.
		CPos[] AlliedReservationCenters()
		{
			List<CPos> centers = null;
			foreach (var (key, claim) in ExpansionClaims.Claims)
			{
				if (key.Owner == player || !key.Owner.IsAlliedWith(player) || claim.Player != key.Owner || key.Owner.WinState != WinState.Undefined)
					continue;

				var bound = claim.ActorId.HasValue;
				var holderLiveAndOwned = false;
				if (bound)
				{
					var holder = world.GetActorById(claim.ActorId.Value);
					holderLiveAndOwned = holder != null && !holder.IsDead && holder.IsInWorld && holder.Owner == key.Owner;
				}

				if (!ExpandFixPolicy.AlliedClaimCounts(bound, holderLiveAndOwned, claim.Expires, world.WorldTick))
					continue;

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

		// The own and allied yards, refineries and MCVs within <paramref name="radiusCells"/> (plus one cell of rounding) of a site, as the player can see them now. Ownership first (an enemy actor's type is never read), then
		// Classify: life, visibility, and only then the type. Cost: the actors in the circle (a spatial query like McvNearestVisibleThreatCells), once per hand-out, independent of the total population.
		AccessSnapshot LocalEvidence(CPos site, int radiusCells)
		{
			var local = new AccessSnapshot();
			if (!assetIndexSeeded)
				return local;

			foreach (var a in world.FindActorsInCircle(world.Map.CenterOfCell(site), WDist.FromCells(radiusCells + 1)))
				if (a.Owner == player || allyPlayers.Contains(a.Owner))
					Classify(a, local);

			return local;
		}

		// F3: own lease claims, by MCV (the registry keeps the claim; this map says which claims this planner published).
		readonly Dictionary<uint, CPos> leaseClaimSites = new();

		// FRESH SITE CHECK, the one test every GRANT and every team-expansion ADMISSION / CLAIM WRITE runs just before it acts (Sol HOLDs on a2ac688e and be98ad48). Ranking and selection read the cursor-pass snapshot; an allied MCV, yard
		// or refinery that was not visible when its entry was classified, and became visible since, has no event of its own and is missing from that snapshot until the next pass. So the decision to act is taken on LOCAL EVIDENCE (the
		// own and allied actors within the reservation radius of the site, as the player sees them right now: ownership, life, visibility, then type) plus the allies' registry claims (read from the registry, never from the snapshot).
		// It walks nothing but the actors of one circle, never the index. True = the site is clear for the asking MCV (exceptMcvId: our own MCV that asks is not a competitor of itself; null for an MCV not yet built).
		bool SiteFreshlyClear(CPos site, uint? exceptMcvId, int radius)
		{
			// Unseeded index: no physical evidence exists yet (after a load, before the seed pass), so the site is NOT clear (fail closed; Sonnet HOLD on ab2bc460, point 3).
				if (!assetIndexSeeded)
					return false;

				var local = LocalEvidence(site, radius);
			var taken = new List<CPos>(AlliedReservationCenters());
			foreach (var (id, cell) in ReadPhysicalMcvs(local))
				if (id != exceptMcvId)
					taken.Add(cell);

			var coveredByAlly = false;
			if (McvAllyExclusionOn)
			{
				ReadAlliedAssets(local, out var allyYards, out var allyRefineries);
				coveredByAlly = ExpandFixPolicy.AllyExcluded(site, allyYards, allyRefineries, radius, Info.ClaimRadiusCells);
			}

			return !coveredByAlly && !TakenByMcvSite(site, taken, radius);
		}

		// TEAM EXPANSION: a site that was ranked or selected on the snapshot must pass the fresh check before the planner orders an MCV for it or writes a claim for it (TrySelectExpansionRequest, so the admission and the pending
		// request's re-selection; the replacement claim of RevalidatePendingExpansionSites). Rule off (F2) = the old behaviour, no extra read. A refused site is skipped for TeamSiteRetryTicks without a new query, so a refused site
		// costs one circle query per retry window, not one per bot tick; by then the snapshot pass has caught up. The memo is not saved (a load simply asks again) and is cleared with the snapshot when the alliances change.
		const int TeamSiteRetryTicks = SnapshotRefreshTicks;
		readonly Dictionary<CPos, int> teamSiteRefusedUntil = new();

		bool TeamSiteAdmissible(CPos site)
		{
			if (!McvAllyExclusionOn)
				return true;

			var now = world.WorldTick;
			if (teamSiteRefusedUntil.TryGetValue(site, out var until))
			{
				if (now < until)
					return false;

				teamSiteRefusedUntil.Remove(site);
			}

			if (SiteFreshlyClear(site, null, McvReservationRadius()))
				return true;

			// Unseeded = deferred, not proven: no memo for it, so the next tick asks again (Sonnet HOLD point 3).
			if (!assetIndexSeeded)
				return false;

			teamSiteRefusedUntil[site] = now + TeamSiteRetryTicks;
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} EXPAND-FIX team-expansion site {site} refused on fresh local evidence at tick {now}");
#endif
			return false;
		}

		// The fresh gate for a team-expansion site: admissible (memo + local evidence), or refused. A refusal on PROVEN evidence (index seeded) releases the own unbound claim on that
		// site, so a claim proven blocked stops holding one of the claim slots (Sonnet HOLD point 2). Unseeded = deferred: the claim stays, nothing is memoized.
		bool TeamSiteFresh(CPos site)
		{
			if (EvacuatedCenter(site))
				return false;

			if (TeamSiteAdmissible(site))
				return true;

			if (assetIndexSeeded)
				ReleaseOwnUnboundClaim(site);

			return false;
		}

		void ReleaseOwnUnboundClaim(CPos site)
		{
			var registry = ExpansionClaims;
			if (registry.Claims.TryGetValue((player, site), out var claim) && AvailableUnboundClaim(claim))
				registry.Claims.Remove((player, site));
		}

		// The recovery acquire (TryAcquire) asks the fresh question for each ranked candidate. The answer is cached per tick and asker, and at most AcquireQueryCapPerTick circle queries run per tick: past
		// the cap a candidate is refused (not cached), so one displaced MCV cannot pay one query per atlas site in one tick (Sonnet HOLD point 4). Measured native cost: not measured (no game run in this round).
		const int AcquireQueryCapPerTick = 8;
		int acquireCheckTick = int.MinValue;
		int acquireQueries;
		readonly Dictionary<(CPos Site, uint Asker), bool> acquireClear = new();

		bool RetentionSiteClear(CPos site, uint asker)
		{
			var now = world.WorldTick;
			if (now != acquireCheckTick)
			{
				acquireCheckTick = now;
				acquireQueries = 0;
				acquireClear.Clear();
			}

			// Retention is never capped: a refused cap would demote a site we hold. One query per (site, asker) per tick.
			if (acquireClear.TryGetValue((site, asker), out var cached))
				return cached;

			var clear = SiteFreshlyClear(site, asker, McvReservationRadius());
			acquireClear[(site, asker)] = clear;
			return clear;
		}

		bool AcquireSiteClear(CPos site, uint asker)
		{
			var now = world.WorldTick;
			if (now != acquireCheckTick)
			{
				acquireCheckTick = now;
				acquireQueries = 0;
				acquireClear.Clear();
			}

			if (acquireClear.TryGetValue((site, asker), out var cached))
				return cached;

			if (acquireQueries >= AcquireQueryCapPerTick)
				return false;

			acquireQueries++;
			var clear = SiteFreshlyClear(site, asker, McvReservationRadius());
			acquireClear[(site, asker)] = clear;
			if (!clear && assetIndexSeeded)
				ReleaseOwnUnboundClaim(site);

			return clear;
		}

		// F3, at the hand-out: the site is published as an actor-bound claim in the team registry in the same step that grants it, after being revalidated against what the allies hold right now
		// (their claims and the MCVs standing near the site). The first hand-out of a tick wins, in the sim's fixed bot order; the other bot is refused and takes its next field. False = refused.
		bool TryPublishLeaseClaim(Actor mcv, CPos site)
		{
			if (!McvLeasePublishOn)
				return true;

			// A GRANT is decided on the fresh local check (SiteFreshlyClear: local, visibility-complete evidence, never the cursor-pass snapshot; Sol HOLD on a2ac688e). Nothing here walks the index, and a refusal
			// changes nothing: no claim, lease or order is released (the caller takes the next field).
			var radius = McvReservationRadius();
			if (!SiteFreshlyClear(site, mcv.ActorID, radius))
			{
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} EXPAND-FIX F3 hand-out of MCV {mcv.ActorID} to {site} refused: an ally holds, covers or stands within {radius} cells at tick {world.WorldTick}");
#endif
				return false;
			}

			// The record of what this planner published is not proof that the claim is still in the registry (a load drops it, the registry's own cleanup can too): the registry is read each time, so a lost claim is published again here.
			var registry = ExpansionClaims;
			var recordMatches = leaseClaimSites.TryGetValue(mcv.ActorID, out var held) && held == site;
			var present = registry.Claims.TryGetValue((player, site), out var existing);
			var step = ExpandFixPolicy.NextLeaseClaimStep(recordMatches, present && existing.Lease && existing.ActorId == mcv.ActorID, present);
			if (step == LeaseClaimStep.Keep)
				return true;

			ReleaseLeaseClaim(mcv.ActorID);

			// An own team-expansion claim already sits on this exact site: it reserves it, and it is not ours to replace.
			if (step == LeaseClaimStep.ForeignHolds)
				return true;

			registry.Claims[(player, site)] = new ExpansionClaim(player, world.WorldTick, mcv.ActorID, 0, Lease: true);
			leaseClaimSites[mcv.ActorID] = site;
			RecordLeasePublished(mcv, site, world.WorldTick);
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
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

		// F4 (USER ruling 12-05): the safe-path fallback deploys an MCV at the main base ONLY when the player has no construction yard at all. A remote yard counts: the MCV then waits or takes the next field, strategic targets
		// included (a null answer here is "no base deploy"; what the MCV does instead is the single-owner MCV lane work that follows this package). The yard count is read from the own-yard list of the snapshot, which the seed, the
		// add event and the remove event keep current for our own actors (no index traversal, no replan cache: Replan leaves its cache stale on the tick it loses its last building); each entry is re-checked for life and owner.
		// With the index unseeded (no armed row) the replan's list stands in.
		bool McvFallbackAllowed(Actor mcv)
		{
			var ownYards = 0;
			if (assetIndexSeeded)
			{
				foreach (var y in snapshot.OwnYards)
					if (y.Owner == player && !y.IsDead && y.IsInWorld)
						ownYards++;
			}
			else
				ownYards = ownYardCells.Count;

			var allowed = ExpandFixPolicy.FallbackAllowed(ownYards > 0);
#if CAMEO_DEV_LOGGING
			if (allowed)
			{
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} EXPAND-FIX F4 MCV {mcv.ActorID} is the last-yard recovery (no own construction yard): the base fallback stays allowed at tick {world.WorldTick}");
			}
			else if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} EXPAND-FIX F4 MCV {mcv.ActorID} not sent to the base: {ownYards} own construction yard(s) stand, the MCV waits or takes the next field at tick {world.WorldTick}");
#endif
			RecordFallbackGuard(mcv, allowed, ownYards, world.WorldTick);
			return allowed;
		}

#if CAMEO_DEV_LOGGING
		readonly HashSet<(int Field, string Reason)> expandFixLogged = new();

		// A field's verdict is written once per reason (the gate runs every replan).
		void ExpandFixFieldLog(FieldScore field, string reason, string detail)
		{
			if (expandFixLogged.Add((field.Index, reason)))
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} EXPAND-FIX {reason} field {field.Index} at {field.Center}: {detail} at tick {world.WorldTick}");
		}
#endif
	}
}
