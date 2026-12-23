#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// CRAWL-REACH-02 slice A (plan CRAWL_MIDDLE_02_PLAN_01, USER ruling 12-08: the crawl reaches the most valuable fields wherever the map puts them; never a centre bias, never a per-map rule).
	// The start gate admitted a field only within the short range of a construction YARD; a human places from ANY building that gives buildable area. With the row on, the frontier (every own
	// building whose grant is enabled and of the link's area type) is the anchor set, and a field within the learned StartHops of it may start a crawl. The own-actor pass already builds the cell
	// list and the field loop already measures the nearest-anchor hops, so the rule is O(1) per field and allocates nothing after the pass.
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateCrawlPlacementAnchors;
		bool CrawlPlacementAnchorsOn => Info.CrawlPlacementAnchors && CrawlFieldLookaheadOn && !ablateCrawlPlacementAnchors.Off(player, AblationIds.CrawlPlacementAnchors);

		const int CrawlStartHopsRefreshTicks = 250;
		int crawlStartHopsTick = int.MinValue;
		int crawlStartHops;

		// The learned StartHops (knob crawl.start_hops, bounds 1..4, prior Info.CrawlStartHops, or McvFarFieldStartHops with MCV-FAR-FIELD-01 on): refreshed at most every 250 ticks, read through the same learned-knob seam as the refinery knobs.
		int CrawlStartHopsLearned
		{
			get
			{
				var tick = world.WorldTick;
				if (crawlStartHopsTick == int.MinValue || tick - crawlStartHopsTick >= CrawlStartHopsRefreshTicks || tick < crawlStartHopsTick)
				{
					crawlStartHopsTick = tick;
					var prior = McvFarField.StartHopsPrior(McvFarFieldOn, Info.McvFarFieldStartHops, Info.CrawlStartHops);
					crawlStartHops = RefineryLearn.Resolve(RefineryKnobs, CrawlStartGate.StartHopsKnob, CrawlStartGate.ClampStartHops(prior),
						CrawlStartGate.MinStartHops, CrawlStartGate.MaxStartHops);
				}

				return crawlStartHops;
			}
		}

		// Whether an own actor is a placement anchor of the crawl link: the engine's own-actor rule (Building.IsCloseEnoughToBase), see CrawlStartGate.GrantServes and ServesWithBuildRadius.
		// Allied anchors are not read here (the fog rule); the allied yards of crawl_ally_anchor stay in the yard list the cap and the yard rule measure from.
		bool ServesAsCrawlAnchor(Actor a, IReadOnlySet<string> linkAreaTypes, bool buildRadiusOn, bool linkRequiresBaseProvider,
			IReadOnlyList<(CPos Cell, int RangeCells)> baseProviders)
		{
			var constrained = buildRadiusOn && linkRequiresBaseProvider;
			if (!CrawlStartGate.ServesWithBuildRadius(buildRadiusOn, linkRequiresBaseProvider, constrained && CrawlStartGate.InBaseProviderRange(a.Location, baseProviders)))
				return false;

			var isYard = constructionYardTypes.Contains(a.Info.Name);
			foreach (var g in a.TraitsImplementing<GivesBuildableArea>())
				if (CrawlStartGate.GrantServes(g.AreaTypes, g.Info.OnlyAllowPlacementFromSelf, isYard, linkAreaTypes))
					return true;

			return false;
		}

#if CAMEO_DEV_LOGGING
		int crawlStartRefusalField = -1;
		int crawlStartRefusalTick = int.MinValue;
		const int CrawlStartRefusalRepeatTicks = 1500;

		// DEV: the numbers behind a refused start (blocker 1 of CRAWL_MIDDLE_DIAG_01), once per field and again every 1500 ticks while it stays refused, so a replay shows the distance to the yard and to the
		// frontier, the hops against the StartHops window and where the field ranks by value. The value rank is a count over the scored list and runs only here, never in a release.
		void LogCrawlStartRefusal(FieldScore field, IReadOnlyList<CPos> frontier)
		{
			var tick = world.WorldTick;
			if (crawlStartRefusalField == field.Index && tick - crawlStartRefusalTick < CrawlStartRefusalRepeatTicks)
				return;

			crawlStartRefusalField = field.Index;
			crawlStartRefusalTick = tick;
			var yards = CrawlAnchorCells();
			var toYard = -1;
			foreach (var y in yards)
			{
				var d = (y - field.Center).Length;
				if (toYard < 0 || d < toYard)
					toYard = d;
			}

			var toFrontier = -1;
			foreach (var c in frontier)
			{
				var d = (c - field.Center).Length;
				if (toFrontier < 0 || d < toFrontier)
					toFrontier = d;
			}

			var rank = 1;
			var scored = LastScores;
			if (scored != null)
				foreach (var s in scored)
					if (s.Value > field.Value)
						rank++;

			var on = CrawlPlacementAnchorsOn;
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): seat={player.InternalName} " + CrawlStartGate.RefusalText(field.Index, field.Center, toYard, toFrontier, field.Hops,
					on ? CrawlStartHopsLearned : 0, on, rank, scored?.Count ?? 0) + $", tick {tick}");
		}
#endif

		// The own BaseProvider ranges, collected only when the lobby build radius is on and the link RequiresBaseProvider (Cameo's default is off, so the common case builds nothing).
		List<(CPos Cell, int RangeCells)> CollectCrawlBaseProviders()
		{
			var providers = new List<(CPos Cell, int RangeCells)>();
			foreach (var bp in world.ActorsWithTrait<BaseProvider>())
				if (bp.Actor.Owner == player && !bp.Actor.IsDead && bp.Actor.IsInWorld && !bp.Trait.IsTraitDisabled)
					providers.Add((bp.Actor.Location, bp.Trait.Info.Range.Length / 1024));

			return providers;
		}
	}
}
