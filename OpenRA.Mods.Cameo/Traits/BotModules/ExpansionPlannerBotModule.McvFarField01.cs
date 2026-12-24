#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion


// MCV-FAR-FIELD-01 (row mcv_far_field_01; USER 12-23: the MCV takes the far field, the base crawls to the near one).
// Seen in game cf165f74: the second MCV went to a field 17 cells from the main yard. It was three link hops from the nearest building, so it counted as an MCV field
// (McvMinHops 3) and the crawl could not start toward it (crawl.start_hops 2). With the row on, the crawl's own start gate splits the free fields, no second limit:
// - a field the crawl may start toward now (CrawlLookaheadEligible) is the crawl's; one it could start toward but has parked is near, too;
// - an MCV is offered every other field first, in the existing order (McvSite) and through the existing zone, half, path and route tests, the enemy half included;
// - the near fields are offered when no other field is left, and on the last try of an ask, so an MCV always gets its field before the base fallback;
// - a field the old hop floor or the old yard band kept from the MCVs is open to them when the crawl does not take it, so every free field has an owner.
// Without the main yard there is no order between near and far. It scores nothing, orders nothing and adds no route search.
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class ExpansionPlannerBotModule
	{
		/// <summary>What the crawl's start gate says about a field: not in its window (or taken by an MCV), startable now, or in the window but parked.</summary>
		public enum McvFieldSide { Far, Crawl, CrawlParked }

		/// <summary>The pure rules of MCV-FAR-FIELD-01, free of world state.</summary>
		public static class McvFarField
		{
			/// <summary>True while an own construction yard stands within rangeCells of the start position: the base can crawl by itself.</summary>
			public static bool HomeYardStands(IReadOnlyList<CPos> yards, CPos home, int rangeCells)
			{
				for (var i = 0; i < yards.Count; i++)
					if ((yards[i] - home).LengthSquared <= (long)rangeCells * rangeCells)
						return true;

				return false;
			}

			/// <summary>The side from the crawl's two answers: may it start toward the field now, and does the field lie in its start window (parks not counted).</summary>
			public static McvFieldSide Side(bool startsNow, bool inWindow) =>
				startsNow ? McvFieldSide.Crawl : inWindow ? McvFieldSide.CrawlParked : McvFieldSide.Far;

			/// <summary>
			/// Whether a free field the old hop floor or yard band refused is an MCV field after all: the crawl does not take it now. A field already in reach (0 hops) needs a refinery, not an MCV,
			/// and one next to an allied yard is that ally's (EXPAND-FIX-01 F1).
			/// </summary>
			public static bool Opens(int hops, bool nextToAllyYard, McvFieldSide side) => hops > 0 && !nextToAllyYard && side != McvFieldSide.Crawl;

			/// <summary>Whether this ask turns to the near fields now: nothing else was found, or it is the last try before the fallback.</summary>
			public static bool OfferNear(bool farFirst, bool nearTier, bool found, int attempt, int attempts) =>
				farFirst && !nearTier && (!found || attempt >= attempts - 1);

			/// <summary>The prior of crawl.start_hops: the row's own value while it is on, the configured one when it is off or ablated. A learned factor applies to either.</summary>
			public static int StartHopsPrior(bool rowOn, int armed, int configured) => rowOn ? armed : configured;
		}

		AblationLatch ablateMcvFarField; // ABLATE-01 hook mcv_far_field_01 (DEV provider only; release = on): off = every field at McvMinHops or more is an MCV field, as before

		// CrawlPlacementAnchorsOn is part of it: only then does the crawl start gate read crawl.start_hops.
		bool McvFarFieldOn => Info.McvFarField && CrawlPlacementAnchorsOn && !ablateMcvFarField.Off(player, AblationIds.McvFarField01);

		/// <summary>Read once per ask or scan: the row is on and the main yard stands, so far fields come first.</summary>
		bool McvFarFieldFirst() => McvFarFieldOn && McvFarField.HomeYardStands(ownYardCells, player.HomeLocation, McvShortCrawlRange());

		/// <summary>
		/// The one answer the MCV request, the hand-out and the MCV gate share. It asks the crawl's own admission, on the claim snapshot the crawl judges with this tick.
		/// A field under an MCV lease or claim is reserved for the crawl, so a running trip is never on the crawl's side. The committed goal is not asked here: the MCV gate already refuses it (ActiveCrawlDestination).
		/// </summary>
		McvFieldSide McvFieldSideOf(FieldScore field)
		{
			CrawlGoalContext(out var yards, out var claims);
			var startsNow = CrawlLookaheadEligible(field, yards, claims);
			return McvFarField.Side(startsNow, startsNow || CrawlStartEligible(field, yards, claims));
		}

		/// <summary>EXPAND-FIX-01 F1, kept for the fields this row opens: the same hop floor and yard band as the old gate, measured from the visible allied yards only.</summary>
		bool McvFieldNextToAllyYard(CPos center, McvExpandContext x) =>
			x is { AllyAccess: true } && x.AllyYards.Count > 0
			&& (IsShortCrawlField(center, x.AllyYards)
				|| Hops(ExpandFixPolicy.NearestDistance(center, x.AllyYards), Info.ReachCells, Info.LinkStepCells) < Info.McvMinHops);

#if CAMEO_DEV_LOGGING
		readonly HashSet<(uint Mcv, int Field)> mcvFarPickLogged = [];
		const int McvFarPickLogFields = 12;

		/// <summary>
		/// One line per MCV and picked field, at most 12 fields: why each one was or was not the pick. The reservations and the active crawl are read once, no path or deploy-cell test runs
		/// (those refusals have their own lines: LC3, BZ, MS-0).
		/// </summary>
		void McvFarPickLog(Actor mcv, FieldScore pick, bool farFirst, bool nearTier, McvSafeContext safe, System.Func<FieldScore, double> weight, int tick)
		{
			if (!Info.McvFarField || !OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world) || !mcvFarPickLogged.Add((mcv.ActorID, pick.Index)))
				return;

			var reserved = McvReservationCenters(mcv.ActorID);
			var activeCrawl = ActiveCrawlField();
			var parts = new List<string>(McvFarPickLogFields);
			foreach (var f in LastScores)
			{
				if (f.Hops <= 0)
					continue;

				if (parts.Count == McvFarPickLogFields)
					break;

				var side = McvFieldSideOf(f);
				var why = f.Index == pick.Index ? "pick"
					: parkedUntil.TryGetValue(f.Index, out var until) && tick < until ? "parked"
					: !LongMcvFieldEligible(f, reserved, activeCrawl) ? "gate"
					: safe != null && !McvSafeSiteAllowed(safe, f) ? "zone"
					: safe != null && McvSafeCellInEnemyHalf(safe, f.Center, -1) ? "enemy_half"
					: "open";
				parts.Add($"{f.Index}@{f.Center} v{f.Value} h{f.Hops} d{(f.Center - mcv.Location).Length} w{(weight?.Invoke(f) ?? 1.0):F2} {side} {why}");
			}

			Log.Write("debug", $"MCV-FAR-FIELD-01 seat={player.InternalName} mcv={mcv.ActorID} at={mcv.Location} field={pick.Index} far_first={farFirst} near_tier={nearTier} " +
				$"start_hops={CrawlStartHopsLearned} fields=[{string.Join("; ", parts)}] tick={tick}");
		}
#endif
	}
}
