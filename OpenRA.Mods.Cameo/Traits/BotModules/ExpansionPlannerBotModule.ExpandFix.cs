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
using System.Runtime.CompilerServices;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// EXPAND-FIX-01 (RCA EXPAND_RCA_CODE_01, playtest 2026-12-04): bots sent MCVs next to own or allied MCVs and yards, and into ground a crawl already covers.
	// F1 McvAllyAccess, F2 McvAllyExclusion, F3 McvLeasePublish, F4 McvFallbackGuard. Each has its own switch (off in code, armed in the generic yaml) and ablation row.
	// Every rule here reads own actors, allied actors the player can see, and values the planner already holds; it never reads an ally's orders or hidden state.
	public partial class ExpansionPlannerBotModule
	{
		/// <summary>How often the visible allied yards and refineries are re-read (ticks). A site decision tolerates a second of lag; the scan stays off the hot path.</summary>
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

			/// <summary>F3: a published lease is read while it is at most <paramref name="ttlTicks"/> old.</summary>
			public static bool LeaseFresh(int now, int stamp, int ttlTicks) => now - stamp <= ttlTicks;

			/// <summary>F4: the base fallback is only for an MCV with no lease and no own yard or other own MCV already at the base.</summary>
			public static bool FallbackAllowed(bool holdsLease, bool ownYardNearBase, bool otherOwnMcvNearBase) =>
				!holdsLease && !ownYardNearBase && !otherOwnMcvNearBase;
		}

		/// <summary>What one pass of the long-MCV gate reads, captured once (the gate runs per field). Null = both rows off = the gate reads the own yards and ClaimRadiusCells exactly as before.</summary>
		sealed record McvExpandContext(IReadOnlyList<CPos> Anchors, IReadOnlyList<CPos> AllyYards, IReadOnlyList<CPos> AllyRefineries,
			int ReservationRadius, bool AllyAccess, bool AllyExclusion);

		/// <summary>F3: the own MCV lease sites each planner published, per owner. Read-only for the readers; the owner replaces its own entry every replan.</summary>
		sealed class McvLeaseBoard
		{
			public readonly Dictionary<OpenRA.Player, (CPos[] Sites, int Stamp)> Sites = new();
		}

		static readonly ConditionalWeakTable<World, McvLeaseBoard> McvLeaseBoards = new();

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
		CPos[] alliedYardCells = [];
		CPos[] alliedRefineryCells = [];

		McvExpandContext expandContext;
		int expandContextTick = int.MinValue;

		// Visible allied yards and refineries, re-read every AlliedAssetsRefreshTicks (own actors are never listed; an actor out of view is never read).
		void RefreshAlliedAssets()
		{
			var now = world.WorldTick;
			if (alliedAssetsTick != int.MinValue && now - alliedAssetsTick < AlliedAssetsRefreshTicks)
				return;

			alliedAssetsTick = now;
			List<CPos> yards = null;
			foreach (var a in world.ActorsHavingTrait<GivesBuildableArea>())
				if (IsVisibleAlly(a) && constructionYardTypes.Contains(a.Info.Name))
					(yards ??= new List<CPos>()).Add(a.Location);

			List<CPos> refineries = null;
			foreach (var a in world.ActorsHavingTrait<Refinery>())
				if (IsVisibleAlly(a))
					(refineries ??= new List<CPos>()).Add(a.Location);

			alliedYardCells = yards?.ToArray() ?? [];
			alliedRefineryCells = refineries?.ToArray() ?? [];
		}

		bool IsVisibleAlly(Actor a) =>
			!a.IsDead && a.IsInWorld && a.Owner != player && a.Owner.RelationshipWith(player) == PlayerRelationship.Ally && a.CanBeViewedByPlayer(player);

		int McvShortCrawlRange() => CrawlFieldLookahead.ShortRange(CrawlMaxDistanceCells(), Info.ReachCells, Info.LinkStepCells, Info.McvMinHops);

		/// <summary>F2: the radius around an MCV site inside which a field is not an MCV target.</summary>
		int McvReservationRadius() => ExpandFixPolicy.ReservationRadius(McvAllyExclusionOn, Info.ClaimRadiusCells, McvAllyExclusionOn ? McvShortCrawlRange() : 0);

		// One context per tick: the gate runs per field and per MCV, and nothing it reads moves inside a tick.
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

			RefreshAlliedAssets();
			IReadOnlyList<CPos> anchors = ownYardCells;
			if (access && alliedYardCells.Length > 0)
				anchors = CrawlAnchors(ownYardCells, alliedYardCells);

			return expandContext = new McvExpandContext(anchors, alliedYardCells, alliedRefineryCells,
				ExpandFixPolicy.ReservationRadius(exclusion, Info.ClaimRadiusCells, exclusion ? McvShortCrawlRange() : 0), access, exclusion);
		}

		// F3: the planner publishes the sites of its own MCV leases every replan (own entry replaced, or removed with the row off).
		void PublishMcvLeases()
		{
			var board = McvLeaseBoards.GetValue(world, _ => new McvLeaseBoard());
			if (!McvLeasePublishOn)
			{
				board.Sites.Remove(player);
				return;
			}

			var sites = mcvLeases.Count == 0 ? [] : mcvLeases.Centers().ToArray();
			board.Sites.TryGetValue(player, out var previous);
			board.Sites[player] = (sites, world.WorldTick);
#if CAMEO_DEV_LOGGING
			if (previous.Sites == null ? sites.Length > 0 : !previous.Sites.SequenceEqual(sites))
				Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} EXPAND-FIX F3 published {sites.Length} MCV lease site(s) to the team at tick {world.WorldTick}");
#endif
		}

		// F3: the lease sites the allies published, while fresh (a dead or stopped planner stops reserving).
		IEnumerable<CPos> AlliedPublishedLeaseCenters()
		{
			if (!McvLeaseBoards.TryGetValue(world, out var board))
				yield break;

			var now = world.WorldTick;
			var ttl = Math.Max(1, Info.ReplanTicks) * Math.Max(1, Info.McvLeasePublishTtlReplans);
			foreach (var (owner, entry) in board.Sites)
			{
				if (owner == player || !owner.IsAlliedWith(player) || owner.WinState != WinState.Undefined || !ExpandFixPolicy.LeaseFresh(now, entry.Stamp, ttl))
					continue;

				foreach (var site in entry.Sites)
					yield return site;
			}
		}

		// F4: the safe-path fallback deploys an MCV at the main base only when that adds a yard where there is none near: no lease, no own yard and no other own MCV within the radius of the base.
		bool McvFallbackAllowed(Actor mcv)
		{
			var origin = baseCenter.Value;
			var radius = Math.Max(1, Info.McvFallbackBaseRadiusCells);
			var holdsLease = mcvLeases.Holds(mcv.ActorID);
			var yardNear = ownYardCells.Any(y => (y - origin).Length <= radius);
			var mcvNear = world.ActorsHavingTrait<Transforms>().Any(a => a != mcv && a.Owner == player && a.IsInWorld && !a.IsDead
				&& a.Info.HasTraitInfo<MobileInfo>() && RoleOf(a.Info) != McvRole.BaseBuilding && (a.Location - origin).Length <= radius);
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
