#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Linq;
using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class ExpansionPlannerBotModule
	{
		readonly List<RefineryAnchorClaim> firstServiceClaims = new();
		readonly Dictionary<CPos, int> firstServiceRetry = new();
		readonly Dictionary<int, int> firstServiceFieldRetry = new();
		readonly HashSet<int> firstServiceOwnZones = new();
		readonly HashSet<int> firstServiceOwnFields = new();
		int firstServiceOwnTick = -1;
#if CAMEO_DEV_LOGGING
		readonly Dictionary<int, string> firstServiceReasons = new();
#endif

		void ReplanFirstService(List<int> order, BaseBuilderBotModuleCA builder, int tick)
		{
			firstServiceClaims.Clear();
			if (!LawActive || !RefDemandZones)
				return;

			// ClaimOrder already applies reach, coverage, active reservations and parks. Use the same zone model,
			// and identify connected patches separately from the zone indices stored in each claim.
			foreach (var i in order)
			{
				var zone = anchorFieldIds[i];
				if (zone < 0 || zone >= fieldCellsById.Count)
					continue;

				var claim = new RefineryAnchorClaim(anchors[i], ClaimFieldCenter(zone, anchors[i]), zone, 1, fieldCellsById[zone]);
				var reason = FirstServiceReason(claim, i, builder, tick);
				if (reason == "eligible")
					firstServiceClaims.Add(claim);

				FirstServiceZoneRow(zone, claim.Anchor, reason);
			}

#if CAMEO_DEV_LOGGING
			for (var i = 0; i < anchorFieldIds.Length && i < anchors.Count; i++)
			{
				var zone = anchorFieldIds[i];
				if (zone >= 0 && demandVerdictTick == tick && i < demandVerdicts.Length && demandVerdicts[i] == RefineryDemand.Verdict.Demand && !order.Contains(i))
					FirstServiceZoneRow(zone, anchors[i], FlushClaimExcluded(i) ? "no_legal_flush_site"
						: FirstServiceRetryBlocked(i, tick) ? "retry_after_defer"
						: CoverageUnknown(i) ? "coverage_unknown" : "not_in_reach_or_reserved");
			}
#endif
		}

		string FirstServiceReason(RefineryAnchorClaim claim, int index, BaseBuilderBotModuleCA builder, int tick)
		{
			if (DemandVerdict(index) != RefineryDemand.Verdict.Demand)
				return "no_demand";

			var field = ResourceFieldIdForClaim(claim);
			RefreshFirstServiceOwn(tick);
			if (firstServiceOwnZones.Contains(claim.FieldId) || field >= 0 && firstServiceOwnFields.Contains(field))
				return "own_refinery_standing";

			if (AnchorCommittedForClaims(index, tick) || field >= 0 && ResourceFieldPending(field))
				return "placement_pending";

			if (FirstServiceRetryBlocked(index, tick))
				return "retry_after_no_site";

			if (!builder.ExpansionRefinerySafe(claim.Anchor))
				return "unsafe";

			if (!RefineryFlushOn || flushSites.Verdict(FlushClaimKey(claim.FieldId), out _) != RefineryFlushVerdict.Placeable)
				return "waiting_for_site_proof";

			return "eligible";
		}

		bool FirstServiceRetryBlocked(int index, int tick)
		{
			if (firstServiceRetry.Count == 0 && firstServiceFieldRetry.Count == 0)
				return false;

			var field = ResourceFieldIdForAnchor(index);
			return field >= 0 && firstServiceFieldRetry.TryGetValue(field, out var fieldUntil) && !RefFirstServiceCA.CanRetry(fieldUntil, tick)
				|| firstServiceRetry.TryGetValue(anchors[index], out var until) && !RefFirstServiceCA.CanRetry(until, tick);
		}

		void RefreshFirstServiceOwn(int tick)
		{
			if (firstServiceOwnTick == tick)
				return;

			firstServiceOwnTick = tick;
			firstServiceOwnZones.Clear();
			firstServiceOwnFields.Clear();
			var cells = FriendlyRefineryCells();
			for (var n = 0; n < cells.Count; n++)
			{
				if (!friendlyRefineryOwn[n])
					continue;

				var zone = NearestZone(cells[n]);
				if (zone < 0 || zone >= zoneResourceFieldIds.Length)
					continue;

				firstServiceOwnZones.Add(zone);
				firstServiceOwnFields.Add(zoneResourceFieldIds[zone]);
			}
		}

		RefineryAnchorClaim? IBotExpansionTargetProvider.FirstServiceClaim(Func<RefineryAnchorClaim, bool> reserved)
		{
			var reader = (IBotExpansionTargetProvider)this;
			foreach (var claim in firstServiceClaims)
				if (!reserved(claim) && reader.FirstServiceCurrent(claim))
					return claim;

			return null;
		}

		bool IBotExpansionTargetProvider.FirstServiceCurrent(RefineryAnchorClaim claim)
		{
			if (!((IBotExpansionTargetProvider)this).RefineryClaimCurrent(claim))
				return false;

			var index = anchors.IndexOf(claim.Anchor);
			var builder = baseBuilders.FirstOrDefault(t => t.IsTraitEnabled());
			return index >= 0 && builder?.RefFirstServiceArmed == true && !AnchorBlockedForClaims(index, world.WorldTick)
				&& FirstServiceReason(claim, index, builder, world.WorldTick) == "eligible";
		}

		int IBotExpansionTargetProvider.FirstServiceFieldId(RefineryAnchorClaim claim) => ResourceFieldIdForClaim(claim);

		bool IBotExpansionTargetProvider.FirstServiceSameField(RefineryAnchorClaim a, RefineryAnchorClaim b)
		{
			var field = ResourceFieldIdForClaim(a);
			return a.Anchor == b.Anchor || field >= 0 && field == ResourceFieldIdForClaim(b);
		}

		void IBotExpansionTargetProvider.FirstServiceDefer(RefineryAnchorClaim claim, FirstServiceReleaseReason reason)
		{
			if (reason == FirstServiceReleaseReason.SavingDeadline)
			{
				FirstServiceZoneRow(claim.FieldId, claim.Anchor, "saving_deadline");
				return;
			}

			var until = world.WorldTick + RefFirstServiceCA.RetryTicks(reason);
			var field = ResourceFieldIdForClaim(claim);
			if (field >= 0)
				firstServiceFieldRetry[field] = until;
			else
				firstServiceRetry[claim.Anchor] = until;

			FirstServiceZoneRow(claim.FieldId, claim.Anchor, reason == FirstServiceReleaseReason.ReadyDeadline ? "ready_search_timeout" : "ready_no_site");
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void FirstServiceZoneRow(int zone, CPos anchor, string reason)
		{
#if CAMEO_DEV_LOGGING
			if (!CrawlDecisionLogOn || firstServiceReasons.TryGetValue(zone, out var last) && last == reason)
				return;

			firstServiceReasons[zone] = reason;
			// "path": the unsafe here is ExpansionRefinerySafe (quiet ticks); the A2 verdict is the exp_ref_unsafe row.
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId).Int("seat", Seat)
				.Str("topic", "ref_first_service_zone").Int("zone", zone).Int("x", anchor.X).Int("y", anchor.Y).Str("reason", reason)
				.Str("path", reason == "unsafe" ? "quiet_ticks" : null));
#endif
		}
	}
}
