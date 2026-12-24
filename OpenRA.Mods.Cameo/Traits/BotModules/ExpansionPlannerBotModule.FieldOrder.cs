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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// FIELD-ORDER-VALUE-01 (USER 12-22, row field_order_value_01), stage S1: the refinery claim order. With the switch on, every claim order is reordered
	/// after ClaimOrder made it (ClaimOrder itself is unchanged): the fields with no refinery on their whole resource patch come first, by a score: value per unit and full stock from the rules
	/// and the authored map (public knowledge, the same reading as the team expansion ranking), distance, and the remembered enemy threat at the zone
	/// (the bot's own memory; no enemy state is read). The refinery demand counts do not change. Off = the claim order as before.
	/// </summary>
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateFieldOrder;
		bool FieldOrderOn => Info.FieldOrderValue && RefDemandZones && !ablateFieldOrder.Off(player, AblationIds.FieldOrderValue01);

		// Per zone, built once for a zone model: the mean value of one unit and the full stock (credits) of the zone's whole resource patch.
		List<CPos> fieldValueZones;
		int[] zoneValuePerUnit = Array.Empty<int>();
		long[] zoneStock = Array.Empty<long>();

		// The last reading per zone, for the row.
		int[] zoneLastDist = Array.Empty<int>();
		int[] zoneLastDanger = Array.Empty<int>();
		long[] zoneLastScore = Array.Empty<long>();
		int[] zoneDangerTick = Array.Empty<int>();

		int fieldKnobTick = -1;
		int fieldDistBase;
		int fieldStockHalf;
		int fieldDangerHalf;
		int fieldRowTop = -1;
		int fieldRowRunnerUp = -1;

		int FieldGroupOf(int field) => field >= 0 && field < zoneResourceFieldIds.Length ? zoneResourceFieldIds[field] : -1;

		void RefreshFieldKnobs()
		{
			var tick = world.WorldTick;
			if (fieldKnobTick >= 0 && tick - fieldKnobTick < FieldScoreCA.RefreshTicks)
				return;

			fieldKnobTick = tick;
			fieldDistBase = RefineryLearn.Resolve(RefineryKnobs, "field.dist_base_cells", Info.FieldOrderDistBaseCells, 2, 40);
			fieldStockHalf = RefineryLearn.Resolve(RefineryKnobs, "field.stock_half_value", Info.FieldOrderStockHalfValue, 2000, 200000);
			fieldDangerHalf = RefineryLearn.Resolve(RefineryKnobs, "field.danger_half_value", Info.FieldOrderDangerHalfValue, 200, 20000);
		}

		void EnsureZoneValues()
		{
			if (ReferenceEquals(fieldValueZones, zoneAnchors))
				return;

			fieldValueZones = zoneAnchors;
			var n = zoneCellsById.Count;
			zoneValuePerUnit = new int[n];
			zoneStock = new long[n];
			zoneLastDist = new int[n];
			zoneLastDanger = new int[n];
			zoneLastScore = new long[n];
			zoneDangerTick = new int[n];
			Array.Fill(zoneDangerTick, -1);

			var layer = world.WorldActor.TraitOrDefault<IResourceLayer>();
			var values = player.PlayerActor.Info.TraitInfoOrDefault<PlayerResourcesInfo>()?.ResourceValues;
			if (layer == null || values == null)
				return;

			var byIndex = new Dictionary<byte, (int Value, int Density)>();
			foreach (var (type, value) in values)
				if (layer.Info.TryGetResourceIndex(type, out var index) && (!byIndex.TryGetValue(index, out var known) || value > known.Value))
					byIndex[index] = (value, layer.GetMaxDensity(type));

			// Sums per resource patch: its zones share one value and one stock, so a split patch does not look half as rich.
			var credits = new Dictionary<int, long>();
			var units = new Dictionary<int, long>();
			for (var z = 0; z < n; z++)
			{
				var patch = FieldGroupOf(z);
				if (patch < 0)
					continue;

				foreach (var c in zoneCellsById[z])
				{
					if (!world.Map.Contains(c) || !byIndex.TryGetValue(world.Map.Resources[c].Type, out var r))
						continue;

					credits[patch] = credits.GetValueOrDefault(patch) + (long)r.Value * r.Density;
					units[patch] = units.GetValueOrDefault(patch) + r.Density;
				}
			}

			for (var z = 0; z < n; z++)
			{
				var patch = FieldGroupOf(z);
				if (patch < 0 || !credits.TryGetValue(patch, out var total))
					continue;

				zoneStock[z] = total;
				zoneValuePerUnit[z] = FieldScoreCA.MeanValue(total, units[patch]);
			}
		}

		long FieldScoreOf(int field, int distCells)
		{
			EnsureZoneValues();
			if (field < 0 || field >= zoneStock.Length || field >= zoneAnchors.Count)
				return 0;

			RefreshFieldKnobs();
			var tick = world.WorldTick;
			if (zoneDangerTick[field] != tick)
			{
				zoneDangerTick[field] = tick;
				zoneLastDanger[field] = threatProviders.MergedThreatAt(zoneAnchors[field]);
			}

			var score = FieldScoreCA.Score(zoneValuePerUnit[field], zoneStock[field], distCells, zoneLastDanger[field],
				fieldDistBase, fieldStockHalf, fieldDangerHalf);
			zoneLastDist[field] = distCells;
			zoneLastScore[field] = score;
			return score;
		}

		int FieldOfAnchor(int anchorIndex) => anchorIndex >= 0 && anchorIndex < anchorFieldIds.Length ? anchorFieldIds[anchorIndex] : -1;

		// Read once per reorder: which anchors have a friendly refinery standing in their zone or one pending, and which resource patches that covers.
		readonly HashSet<int> fieldCoveredPatches = new();
		bool[] fieldAnchorCovered = Array.Empty<bool>();

		void FieldCoverRefresh(int tick)
		{
			fieldCoveredPatches.Clear();
			var n = Math.Min(anchors.Count, anchorFieldIds.Length);
			if (fieldAnchorCovered.Length != n)
				fieldAnchorCovered = new bool[n];

			for (var a = 0; a < n; a++)
			{
				var covered = ZoneStandingCount(anchorFieldIds[a]) > 0 || AnchorCommittedForClaims(a, tick);
				fieldAnchorCovered[a] = covered;
				var patch = FieldGroupOf(anchorFieldIds[a]);
				if (covered && patch >= 0)
					fieldCoveredPatches.Add(patch);
			}
		}

		// Open = no friendly refinery stands in any zone of the anchor's resource patch and none is pending there. A zone of no patch answers for itself.
		bool FieldPatchOpen(int index)
		{
			if (index < 0 || index >= fieldAnchorCovered.Length || fieldAnchorCovered[index])
				return false;

			var patch = FieldGroupOf(FieldOfAnchor(index));
			return patch < 0 || !fieldCoveredPatches.Contains(patch);
		}

		// The claim order's own distance with no requested yard: to the nearest tile of our buildings.
		int FieldRankCells(int index, IReadOnlyList<CPos> tiles) => NearestTileCells(tiles, anchors[index]);

		/// <summary>The smallest (tile - from).Length, 0 with no tile. PLANNER-COST-01: one root at the end, not one per tile (see ClaimDistanceMemo.Measure). Pure, for the tests.</summary>
		public static int NearestTileCells(IReadOnlyList<CPos> tiles, CPos from)
		{
			var best = int.MaxValue;
			for (var i = 0; i < tiles.Count; i++)
				best = Math.Min(best, (tiles[i] - from).LengthSquared);

			return best == int.MaxValue ? 0 : Exts.ISqrt(best);
		}

		/// <summary>
		/// Called after every ClaimOrder call, before the order is read. The patch rule always holds. The score is used only once a refinery stands (the opening
		/// does not move) and only with no requested yard: for a yard (<paramref name="near"/>) the field nearest to it wins, as ClaimOrder promises. With no
		/// requested yard the unsafe fields go last, because the refinery law reads only the first entry and refuses every refinery when that one is unsafe.
		/// <paramref name="observe"/>: the planner's own order writes the row.
		/// </summary>
		void FieldOrderApply(List<int> order, int[] tiers, IReadOnlyList<CPos> tiles, CPos? near, bool anyRefinery, int tick, bool observe = false)
		{
			if (order.Count == 0 || !FieldOrderOn)
				return;

			EnsureZoneValues();
			FieldCoverRefresh(tick);
			Func<int, long> score = null;
			var scored = anyRefinery && !near.HasValue;
			if (scored)
			{
				var ranks = order.Count > 1 ? claimDistanceMemo.MatchingRanks(anchors, tiles) : null;
				score = a => FieldScoreOf(FieldOfAnchor(a), a >= 0 && a < anchors.Count ? (ranks?[a] ?? FieldRankCells(a, tiles)) : 0);
			}

			FieldScoreCA.Reorder(order, FieldPatchOpen, a => FieldGroupOf(FieldOfAnchor(a)), score, tiers);
			if (!near.HasValue)
			{
				var builder = baseBuilders?.FirstOrDefault(t => t.IsTraitEnabled());
				if (builder != null)
					FieldScoreCA.SafeFirst(order, a => a < 0 || a >= anchors.Count || builder.ExpansionRefinerySafe(anchors[a]));
			}

			if (observe && scored)
				FieldOrderObserved(order, tick);
		}

		// One row per choice: written when the first field of the planner's claim order, or the one behind it, changes. Observation only.
		void FieldOrderObserved(List<int> order, int tick)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			var top = order.Count > 0 ? FieldOfAnchor(order[0]) : -1;
			var runnerUp = order.Count > 1 ? FieldOfAnchor(order[1]) : -1;
			if (top == fieldRowTop && runnerUp == fieldRowRunnerUp)
				return;

			fieldRowTop = top;
			fieldRowRunnerUp = runnerUp;
			if (top < 0 || top >= zoneLastScore.Length || top >= zoneAnchors.Count)
				return;

			var hasRunnerUp = runnerUp >= 0 && runnerUp < zoneLastScore.Length;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "field_order")
				.Int("field", top)
				.Int("patch", FieldGroupOf(top))
				.Int("cx", zoneAnchors[top].X)
				.Int("cy", zoneAnchors[top].Y)
				.Int("value", zoneValuePerUnit[top])
				.Long("stock", zoneStock[top])
				.Int("dist", zoneLastDist[top])
				.Int("danger", zoneLastDanger[top])
				.Long("score", zoneLastScore[top])
				.Int("runner_up", runnerUp)
				.Int("runner_up_patch", hasRunnerUp ? FieldGroupOf(runnerUp) : -1)
				.Long("runner_up_score", hasRunnerUp ? zoneLastScore[runnerUp] : 0));
		}
	}
}
