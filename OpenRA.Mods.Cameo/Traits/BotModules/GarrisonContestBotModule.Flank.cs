#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// GARRISON-FLANK-01 (USER_GARRISON_ANALYSIS_01, design note pending/GARRISON_FLANK_01_DESIGN_01.md). Owner: Sonnet.
	// Step 1: decision rows (topic garrison) for every pass, so a scan that issues nothing says why. Step 2: candidates are ordered by the crawl axis
	// (ExpansionTarget of the expansion provider) before the old nearest-first key; the switch only re-orders, it never removes a candidate.
	public partial class GarrisonContestBotModuleInfo
	{
		[Desc("GARRISON-FLANK-01 (release switch; the DEV row is gc_flank_01): neutral garrisonables ahead of and beside the crawl axis are claimed first, with GarrisonFlankWalkersPerHouse walkers each,",
			"at most GarrisonFlankMaxHouses at once. The axis is own building nearest to the crawl target -> the crawl target (IBotExpansionTargetProvider.ExpansionTarget); no target = the old order.")]
		public readonly bool GarrisonFlank = false;

		[Desc("GARRISON-FLANK-01 prior, learned (gf.lead_cells): cells ahead of the nearest own building along the crawl axis where a house scores best. Range 8-48.")]
		public readonly int GarrisonFlankLeadCells = 26;

		[Desc("GARRISON-FLANK-01 prior, learned (gf.window_cells): cells either side of the lead where the score falls to 0. Range 6-40.")]
		public readonly int GarrisonFlankWindowCells = 18;

		[Desc("GARRISON-FLANK-01 prior, learned (gf.side_cells): cells beside the axis where the score falls to 0. Range 4-30.")]
		public readonly int GarrisonFlankSideCells = 12;

		[Desc("GARRISON-FLANK-01 prior, learned (gf.max_houses): flank claims at once, never above MaxConcurrentClaims (4). Range 1-4.")]
		public readonly int GarrisonFlankMaxHouses = 4;

		[Desc("GARRISON-FLANK-01 prior, learned (gf.walkers_per_house): garrison weight sent into a flank house (the USER sent one). Range 1-4.")]
		public readonly int GarrisonFlankWalkersPerHouse = 1;
	}

	public partial class GarrisonContestBotModule
	{
		const string FlankLeadKnob = "gf.lead_cells";
		const string FlankWindowKnob = "gf.window_cells";
		const string FlankSideKnob = "gf.side_cells";
		const string FlankMaxHousesKnob = "gf.max_houses";
		const string FlankWalkersKnob = "gf.walkers_per_house";
		const int RowHeartbeatTicks = 600;

		AblationLatch ablateFlank; // GARRISON-FLANK-01 row gc_flank_01 (DEV provider only; release = on)
		IBotLearnedKnobs flankKnobs;
		IBotExpansionTargetProvider expansionProvider;
		bool flankProvidersSearched;
		readonly System.Collections.Generic.HashSet<uint> flankClaims = new();

		// The scan's counters (ints, reset each scan): what the decision row reports. No allocation.
		int scanLiveSeen, scanFrozenSeen, scanRejNotNeutral, scanRejNoSpace, scanRejBlocked, scanRejRadius, scanCapable, scanPool, scanIssued;
		string lastRowReason;
		int lastRowTick = int.MinValue;
		CameoLogHub decisionHub;
		bool decisionHubSearched;

		bool FlankOn => Info.GarrisonFlank && !ablateFlank.Off(player, AblationIds.GarrisonFlank);

		void ResetScanCounters()
		{
			scanLiveSeen = scanFrozenSeen = scanRejNotNeutral = scanRejNoSpace = scanRejBlocked = scanRejRadius = scanCapable = scanPool = scanIssued = 0;
		}

		void FlankSearchProviders()
		{
			if (flankProvidersSearched)
				return;

			flankProvidersSearched = true;
			flankKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
			expansionProvider = player.PlayerActor.TraitsImplementing<IBotExpansionTargetProvider>().FirstEnabledTraitOrDefault();
		}

		/// <summary>The crawl axis: the own building nearest to the crawl target, and the target. False with no target or no building.</summary>
		bool FlankAxis(out CPos from, out CPos to)
		{
			from = default;
			to = default;
			FlankSearchProviders();
			var target = expansionProvider?.ExpansionTarget;
			if (target == null)
				return false;

			to = target.Value;
			var best = long.MaxValue;
			var found = false;
			foreach (var b in world.ActorsHavingTrait<Building>())
			{
				if (b.Owner != player || !b.IsInWorld || b.IsDead)
					continue;

				var d = (b.Location - to).LengthSquared;
				if (d < best)
				{
					best = d;
					from = b.Location;
					found = true;
				}
			}

			return found;
		}

		int FlankKnob(string key, int prior, int min, int max) => RefineryLearn.Resolve(flankKnobs, key, Math.Clamp(prior, min, max), min, max);

		// Row off or no axis: every score stays 0 and the caller keeps the old order.
		bool ScoreCandidates(System.Collections.Generic.List<ContestCandidate> list)
		{
			if (!FlankOn || !FlankAxis(out var from, out var to))
				return false;

			var lead = FlankKnob(FlankLeadKnob, Info.GarrisonFlankLeadCells, 8, 48);
			var window = FlankKnob(FlankWindowKnob, Info.GarrisonFlankWindowCells, 6, 40);
			var sideTol = FlankKnob(FlankSideKnob, Info.GarrisonFlankSideCells, 4, 30);
			foreach (var c in list)
			{
				c.FlankScore = GarrisonFlankRules.AheadSide(from.X, from.Y, to.X, to.Y, c.Cell.X, c.Cell.Y, out var ahead, out var side)
					? GarrisonFlankRules.Score(c.MaxWeight, ahead, side, lead, window, sideTol)
					: 0;
			}

			return true;
		}

		// Why a building was not contestable, for the decision row only (ints, no allocation). Order: not neutral/alive, no space, outside the radius, else blocked (claimed, cooldown, ally claim).
		void CountRejection(bool alive, bool neutral, bool hasSpace, bool inRadius)
		{
			if (!alive || !neutral)
				scanRejNotNeutral++;
			else if (!hasSpace)
				scanRejNoSpace++;
			else if (!inRadius)
				scanRejRadius++;
			else
				scanRejBlocked++;
		}

		// Distance in cells of the first (best ranked) candidate from the anchor, for the decision row; -1 with none.
		static int NearestCells(System.Collections.Generic.List<ContestCandidate> candidates, CPos anchor) =>
			candidates.Count == 0 ? -1 : GarrisonFlankRules.ISqrt((candidates[0].Cell - anchor).LengthSquared);

		int FlankMaxHouses() => Math.Min(MaxClaims(), FlankKnob(FlankMaxHousesKnob, Info.GarrisonFlankMaxHouses, 1, 4));

		int FlankWalkers() => FlankKnob(FlankWalkersKnob, Info.GarrisonFlankWalkersPerHouse, 1, 4);

		// Decision log (topic garrison): change-only on the reason, plus a heartbeat. Observation only: no RNG, no order, no world write; a no-op unless the DEV decision log is on.
		void GarrisonRow(string reason, int candidates = 0, int nearestCells = -1, uint building = 0, string name = null, long score = 0, ContestCandidate picked = null)
		{
			var now = world.WorldTick;
			var ordered = reason == "ordered" || reason.StartsWith("claim_closed_", StringComparison.Ordinal);
			if (!ordered && reason == lastRowReason && now - lastRowTick < RowHeartbeatTicks)
				return;

			lastRowReason = reason;
			lastRowTick = now;
			if (!decisionHubSearched)
			{
				decisionHubSearched = true;
				decisionHub = world.WorldActor.TraitOrDefault<CameoLogHub>();
			}

			if (decisionHub?.Decisions.Enabled != true)
				return;

			var line = BotDecisionLine.Begin("decision", now, "garrison_contest")
				.Int("seat", Array.IndexOf(world.Players, player))
				.Str("topic", "garrison")
				.Str("reason", reason)
				.Int("live_seen", scanLiveSeen)
				.Int("frozen_seen", scanFrozenSeen)
				.Int("candidates", candidates)
				.Int("rej_not_neutral", scanRejNotNeutral)
				.Int("rej_no_space", scanRejNoSpace)
				.Int("rej_blocked", scanRejBlocked)
				.Int("rej_radius", scanRejRadius)
				.Int("capable", scanCapable)
				.Int("pool", scanPool)
				.Int("claims", claimWalkers.Count)
				.Int("nearest_cells", nearestCells);
			if (AllOn)
				line = line.Int("all_candidates", scanAllCandidates).Int("all_covers", scanAllCovers);

			if (building != 0)
				line = line.Long("building", building).Str("target", name ?? "?").Long("flank_score", score);
			if (picked != null && AllOn)
				line = line.Long("value", picked.AllValue).Int("v_flank", picked.PmFlank).Int("v_middle", picked.PmMiddle).Int("v_tech", picked.PmTech).Int("v_cover", picked.PmCover);

			decisionHub.Decisions.Commit(line);
		}
	}
}
