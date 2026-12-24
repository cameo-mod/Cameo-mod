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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>REF2-LATE-01 fix B (row ally_home_field_01): the pure rules, free of world state.</summary>
	public static class AllyHomeFieldRule
	{
		/// <summary>An ally with this many standing refineries keeps no field for itself any more.</summary>
		public const int EnoughRefineries = 2;

		// The learned end of every reservation, in game ticks. Below the minimum it always stands and at the maximum it is always over, so neither needs a read.
		public const string HoldUntilKnob = "expand.ally_home_until_tick";
		public const int HoldUntilPrior = 5000;
		public const int HoldUntilMin = 3000;
		public const int HoldUntilMax = 8000;

		/// <summary>The field lies within radius cells of the ally's yard, and that yard is nearer to it than every yard of ours.</summary>
		public static bool InHomeOf(CPos field, CPos allyYard, IReadOnlyList<CPos> ownYards, int radius)
		{
			var ally = (field - allyYard).LengthSquared;
			if (ally > radius * radius)
				return false;

			for (var i = 0; i < ownYards.Count; i++)
				if ((ownYards[i] - field).LengthSquared <= ally)
					return false;

			return true;
		}

		/// <summary>
		/// Whether the reservations open for us: a claim was refused by them and no other field is claimable. Without a refinery they open unless a claim of ours is still in flight (a pending or a
		/// reserved anchor: that field gets our first refinery). With one standing they open only for a refinery on the way that would find no field.
		/// With a refinery standing the coverage check must have finished: a field it has not looked at yet may still be free.
		/// </summary>
		public static bool Opens(int claimable, bool refused, int refineries, bool ownClaim, int underway, int uncheckedFields) =>
			claimable == 0 && refused && (refineries == 0 ? !ownClaim : underway > 0 && uncheckedFields == 0);
	}

	// REF2-LATE-01 fix B (row ally_home_field_01, restraint; REF2_FIX_B_CLAIM_RULE_WORKHORSE_01 7ddc901a). In the build 3 6v6, 8 of 12 first refineries stood in an ally's home; seat 4 lost
	// all four home fields by tick 2055 and got its second refinery at 14005. A field in the home of an ally with fewer than two refineries is not claimable and no crawl destination.
	// It ends when: that ally has two refineries (for good), has no yard or is out of the game; the learned tick is reached; its yard cannot reach the field; or we have no other field (Opens).
	// Beside McvAllyExclusion, not in it: that one keeps MCVs away from allied yards and refineries for the whole game, with no exit. Both read the same snapshot of visible allied buildings.
	// A standing refinery stays, a claim made before stays, a crawl goal committed before stays with its claim, and no item is cancelled.
	public partial class ExpansionPlannerBotModule
	{
		const int AllyHomeUntilRefreshTicks = 250;

		AblationLatch ablateAllyHomeField; // ABLATE-01 hook (DEV provider only; release = on)
		bool AllyHomeFieldOn => Info.AllyHomeField && !ablateAllyHomeField.Off(player, AblationIds.AllyHomeField01);

		// The yards that keep their home fields this tick: built once per tick, at the first question.
		readonly List<(OpenRA.Player Ally, CPos Yard)> allyHomeYards = new();
		readonly Dictionary<OpenRA.Player, int> allyHomeRefineries = new();
		readonly HashSet<OpenRA.Player> allyHomeServed = new();
		readonly Dictionary<(CPos Yard, CPos Field), bool> allyHomeReach = new();
		int allyHomeTick = -1;
		int allyHomeReachTick = -1;
		int allyHomeUntilTick = -1;
		int allyHomeUntil;
		int allyHomeRefusedTick = -1;

		// Our own refinery count at which the reservations opened for us; a refinery won or lost closes them again. -1 = not opened.
		int allyHomeOpenAt = -1;

		// Our last committed crawl goal (resource field number). It outlives the commit, which ends when the crawl reaches the field and the refinery is still to come.
		int allyHomeGoal = -1;

		// Every claim path asks this through AnchorBlockedForClaims. A field that a live reservation or the field gate refuses anyway is left to them, so the learned tick is read only where it decides.
		bool AllyHomeBlocks(int i, int tick)
		{
			var anchor = anchors[i];
			if (!AllyHomeOf(anchor, tick, out var ally) || anchorReservations.LiveAt(anchor, tick) || FieldGateBlocks(i, tick) || !AllyHomeTimeHolds(tick) || AllyHomeOwnGoal(i))
				return false;

			allyHomeRefusedTick = tick;
			AllyHomeHeldRow(ally, anchor);
			return true;
		}

		// The claim at the field of our crawl goal passes like the crawl to it. A zone may join several small fields, so its nearest zone counts too.
		bool AllyHomeOwnGoal(int i) =>
			allyHomeGoal >= 0 && (ResourceFieldIdForAnchor(i) == allyHomeGoal
				|| (RefDemandZones && allyHomeGoal < fields.Count && NearestZone(fields[allyHomeGoal].Center) == i));

		void AllyHomeNoteGoal()
		{
			if (crawlCommitIndex >= 0)
				allyHomeGoal = crawlCommitIndex;
		}

		// From the anchor model, right after it takes over the refinery cells: another count closes what opened at the old one, also when the old count comes back later.
		void AllyHomeModelBuilt(int refineries)
		{
			if (allyHomeOpenAt != refineries)
				allyHomeOpenAt = -1;

			AllyHomeNoteGoal();
		}

		// The crawl asks the same question, else it would build toward a field it may not claim. A committed goal stays (as C7 does for an ally's site claim): a reservation that appears later does not drop it.
		bool AllyHomeKeepsFromCrawl(int field, CPos center)
		{
			var tick = world.WorldTick;
			return field != crawlCommitIndex && AllyHomeOf(center, tick, out _) && AllyHomeTimeHolds(tick);
		}

		bool AllyHomeOf(CPos field, int tick, out OpenRA.Player ally)
		{
			ally = null;
			if (!AllyHomeFieldOn || tick >= AllyHomeFieldRule.HoldUntilMax || allyPlayers == null || allyPlayers.Count == 0)
				return false;

			if (allyHomeTick != tick)
				RefreshAllyHomes(tick);

			if (allyHomeYards.Count == 0 || allyHomeOpenAt == lastRefineryCells.Count)
				return false;

			foreach (var (owner, yard) in allyHomeYards)
				if (AllyHomeFieldRule.InHomeOf(field, yard, ownYardCells, Info.YardRadiusCells) && AllyYardReaches(yard, field))
				{
					ally = owner;
					return true;
				}

			return false;
		}

		void RefreshAllyHomes(int tick)
		{
			allyHomeTick = tick;
			AllyHomeNoteGoal();
			allyHomeYards.Clear();
			allyHomeRefineries.Clear();
			if (allyHomeReachTick < 0 || tick - allyHomeReachTick >= Info.ReachRefreshTicks)
			{
				allyHomeReachTick = tick;
				allyHomeReach.Clear();
			}

			foreach (var a in snapshot.AllyRefineries)
				if (IsVisibleAlly(a))
				{
					var n = allyHomeRefineries.GetValueOrDefault(a.Owner) + 1;
					allyHomeRefineries[a.Owner] = n;

					// For good: an ally that loses a refinery later does not take back a field we already crawl to.
					if (n >= AllyHomeFieldRule.EnoughRefineries)
						allyHomeServed.Add(a.Owner);
				}

			foreach (var a in snapshot.AllyYards)
				if (IsVisibleAlly(a) && a.Owner.WinState == WinState.Undefined && !allyHomeServed.Contains(a.Owner))
					allyHomeYards.Add((a.Owner, a.Location));

			AllyHomeEndedRows();
		}

		bool AllyHomeTimeHolds(int tick)
		{
			if (tick < AllyHomeFieldRule.HoldUntilMin)
				return true;

			if (allyHomeUntilTick < 0 || tick - allyHomeUntilTick >= AllyHomeUntilRefreshTicks)
			{
				allyHomeUntilTick = tick;
				allyHomeUntil = RefineryLearn.Resolve(RefineryKnobs, AllyHomeFieldRule.HoldUntilKnob, AllyHomeFieldRule.HoldUntilPrior,
					AllyHomeFieldRule.HoldUntilMin, AllyHomeFieldRule.HoldUntilMax);
			}

			return tick < allyHomeUntil;
		}

		// The abstract-domain lookup only, no path search: from the ring three cells around the yard (its own cells are blocked) to the field or a cell next to it. Kept for ReachRefreshTicks.
		bool AllyYardReaches(CPos yard, CPos field)
		{
			if (allyHomeReach.TryGetValue((yard, field), out var reaches))
				return reaches;

			return allyHomeReach[(yard, field)] = AllyYardRingReaches(yard, field);
		}

		bool AllyYardRingReaches(CPos yard, CPos field)
		{
			if (pathFinder == null)
				return false;

			foreach (var spec in HarvesterSpecs())
				for (var dy = -3; dy <= 3; dy++)
					for (var dx = -3; dx <= 3; dx++)
					{
						if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != 3)
							continue;

						var source = new CPos(yard.X + dx, yard.Y + dy);
						if (world.Map.Contains(source) && DomainReaches(spec.Locomotor, source, field, true))
							return true;
					}

			return false;
		}

		// A refinery of ours on its way to a field: a pending commit or a reservation of a queued one. An expired one does not count.
		bool AllyHomeOwnClaim(int tick)
		{
			for (var i = 0; i < anchors.Count; i++)
				if (AnchorCommittedForClaims(i, tick))
					return true;

			return false;
		}

		// From the anchor update, after its claim order came out. The next update and every claim after this one see the fields; the order is not searched twice.
		void AllyHomeOpenIfStarved(int claimable, int refineries, int underway, int tick)
		{
			if (allyHomeRefusedTick != tick || allyHomeOpenAt == refineries
				|| !AllyHomeFieldRule.Opens(claimable, true, refineries, refineries == 0 && AllyHomeOwnClaim(tick), underway, coveragePendingAnchors))
				return;

			allyHomeOpenAt = refineries;
			AllyHomeOpenedRow(refineries, underway);
		}

#if CAMEO_DEV_LOGGING
		readonly HashSet<(OpenRA.Player Ally, CPos Field)> allyHomeHeldDev = new();
		readonly HashSet<OpenRA.Player> allyHomeSeatsDev = new();
#endif

		// DEV only: one row per field the first time an ally keeps it from us.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void AllyHomeHeldRow(OpenRA.Player ally, CPos field)
		{
#if CAMEO_DEV_LOGGING
			if (!CrawlDecisionLogOn || !allyHomeHeldDev.Add((ally, field)))
				return;

			allyHomeSeatsDev.Add(ally);
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId).Int("seat", Seat)
				.Str("topic", "ally_home_field").Str("decision", "held").Int("ally", Array.IndexOf(world.Players, ally)).Int("x", field.X).Int("y", field.Y)
				.Int("ally_refineries", allyHomeRefineries.GetValueOrDefault(ally)).Int("own_refineries", lastRefineryCells.Count));
#endif
		}

		// DEV only: one row when an ally that kept a field from us stops doing so. The end by time has no row of its own: no "ended" row means the learned tick ended it.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void AllyHomeEndedRows()
		{
#if CAMEO_DEV_LOGGING
			if (allyHomeSeatsDev.Count == 0 || !CrawlDecisionLogOn)
				return;

			foreach (var ally in world.Players)
			{
				if (!allyHomeSeatsDev.Contains(ally) || allyHomeYards.Exists(y => y.Ally == ally))
					continue;

				allyHomeSeatsDev.Remove(ally);
				decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId).Int("seat", Seat)
					.Str("topic", "ally_home_field").Str("decision", "ended").Int("ally", Array.IndexOf(world.Players, ally))
					.Str("reason", allyHomeServed.Contains(ally) ? "two_refineries" : ally.WinState != WinState.Undefined ? "ally_out" : "no_yard"));
			}
#endif
		}

		// DEV only: we had no other field.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void AllyHomeOpenedRow(int refineries, int underway)
		{
#if CAMEO_DEV_LOGGING
			if (CrawlDecisionLogOn)
				decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId).Int("seat", Seat)
					.Str("topic", "ally_home_field").Str("decision", "opened").Int("own_refineries", refineries).Int("underway", underway));
#endif
		}
	}
}
