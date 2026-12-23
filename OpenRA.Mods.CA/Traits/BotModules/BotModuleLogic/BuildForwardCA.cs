// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string BuildForward01 = "build_forward_01";
	}

	public static class BuildForwardCA
	{
		public static bool Hold(int now, int until, int excess, int before, bool needsPower) =>
			!needsPower && now < until && excess <= before;

		public static (int Tier, long Fallback, int Field, int Area, int Gap, long Gain) Score(int field, int area, int gap, long gain) =>
			(gain > 0 ? 2 : gain == 0 ? 1 : 0, gain > 0 ? 0 : gain, gain > 0 ? -field : 0, area, gap, gain);

		public static bool Deadline(int now, int ready) => now - ready >= 15;

		public static bool Toward(CPos cell, CrawlGoalCA goal) => (cell - goal.Cell).LengthSquared < goal.Before;
	}

	public partial class BaseBuilderBotModuleCA
	{
		AblationLatch ablateBuildForward;
		Dictionary<string, (int Until, int Before)> buildForwardRelief;
		public bool BuildForwardOn => Info.BuildForward && switchesActive && !ablateBuildForward.Off(player, AblationIds.BuildForward01);

		internal bool BuildForwardNeedsSupply => !HardFloorActive || HardFloorWantsPlant ||
			PowerArbiter.HardFloorAtOrBelow(PlayerPower.PowerProvided, PlayerPower.PowerDrained, powerTargetFactorPermille, powerTargetMargin);

		internal bool BuildForwardHold(string load) => BuildForwardOn && buildForwardRelief != null
			&& buildForwardRelief.TryGetValue(load, out var last) && PlayerPower != null
			&& BuildForwardCA.Hold(world.WorldTick, last.Until, PlayerPower.ExcessPower, last.Before, BuildForwardNeedsSupply);

		internal void BuildForwardStarted(string load, int ticks)
		{
			// Only a committed substitution starts the clock. A rejected probe never extends it.
			if (PlayerPower != null)
				(buildForwardRelief ??= new())[load] = (world.WorldTick + ticks, PlayerPower.ExcessPower);
		}
	}

	partial class BaseBuilderQueueManagerCA
	{
		sealed class ForwardPass
		{
			public readonly HashSet<CPos> Covered = new();
			public readonly HashSet<CPos> Tested = new();
			public readonly List<PlaceAnywhereCA.Rect> Own = new();
			public List<PlaceAnywhereCA.Rect> Rects;
			public CrawlGoalCA[] Goals;
			public int CoveredProviders, Provider, Offset;
			public ulong[] Cells;
#if CAMEO_DEV_LOGGING
			public int Target;
#endif
			public CPos? Best;
			public (int Tier, long Fallback, int Field, int Area, int Gap, long Gain) Score;
			public bool Complete;
		}

		readonly ConditionalWeakTable<ProductionItem, ForwardPass> forwardPasses = new();

		// The same paid item and grant on the normal visit and the resumed lane.
		bool TryBuildForward(IBot bot, ProductionQueue queue, ProductionItem item, ActorInfo actor, string orderString, out bool active)
		{
			active = false;
			if (!item.Done || !baseBuilder.BuildForwardOn || !RanksCrawl(item.Item) || orderString != "PlaceBuilding"
				|| baseBuilder.IsRepairDepot(actor) || baseBuilder.Info.DefenseTypes.Contains(item.Item)
				|| IsRefineryItem(item.Item) || actor.HasTraitInfo<AttackBaseInfo>() || actor.HasTraitInfo<PlugInfo>()
				|| !actor.HasTraitInfo<GivesBuildableAreaInfo>() || actor.TraitInfoOrDefault<BuildingInfo>() is not BuildingInfo bi
				|| actor.TraitInfoOrDefault<RequiresBuildableAreaInfo>() is not { } area)
				return false;

			var law = baseBuilder.RefineryLawProvider();
			if (law == null || law.WantedLinkBuilding == item.Item || law.CarriedLinkBuilding == item.Item || law.WantedFrontDefence == item.Item || law is IBotFrontDefenseObjectiveProvider objective
				&& objective.TryGetClaimedFrontDefense(queue.Actor, item.Item, out _))
				return false;

			var pass = forwardPasses.GetValue(item, static _ => new ForwardPass());
			if (pass.Complete)
				return false;

			var deadline = BuildForwardCA.Deadline(world.WorldTick, baseBuilder.CrawlReadyAt(item));
			if (deadline && pass.Best == null)
			{
				pass.Complete = true;
				return false;
			}

			if (!deadline && DeferPlaceAnywhereStep(queue))
			{
				KeepPendingAnywhere(queue, item, BuildingType.Building);
				return true;
			}

#if CAMEO_DEV_LOGGING
			var started = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			defenseMaskActive = false;
			if (!deadline)
				NotePlaceAnywhereStep();

			var reach = Math.Max(0, area.Adjacent);
			if (pass.Rects == null)
			{
				pass.Rects = CrawlHoldRects(actor, bi);
				foreach (var building in playerBuildings)
					if (building.IsInWorld && !building.IsDead && IsGapStructure(building.Info))
					{
						var size = building.Info.TraitInfo<BuildingInfo>().Dimensions;
						pass.Own.Add(new PlaceAnywhereCA.Rect(building.Location.X, building.Location.Y, size.X, size.Y));
					}

				var goals = law.ForwardFields.Distinct().ToList();
				if (goals.Count == 0 && CurrentCrawl()?.Aim is CPos aim)
					goals.Add(aim);

				pass.Goals = goals.Select(g => new CrawlGoalCA(g, pass.Own.Count == 0 ? (baseBuilder.CrawlHome - g).LengthSquared :
					(int)pass.Own.Min(r => CrawlSpreadCA.DistanceSq(r, g)), "field")).OrderBy(g => g.Before).ToArray();
				pass.Rects = pass.Rects.OrderBy(r => pass.Goals.Length == 0 ? 0 : CrawlSpreadCA.DistanceSq(r, pass.Goals[0].Cell)).ToList();
				p1ThreatProviders ??= player.PlayerActor.TraitsImplementing<IBotRegionThreatProvider>().ToArray();
				KeepPendingAnywhere(queue, item, BuildingType.Building);
				return true;
			}

			// Undo the top-left padding of CandidateRect to count one-cell coverage. Slice large bases.
			if (pass.CoveredProviders < pass.Rects.Count)
			{
				var end = Math.Min(pass.Rects.Count, pass.CoveredProviders + CrawlSpreadPass.ProvidersPerList);
				while (pass.CoveredProviders < end)
				{
					var rect = pass.Rects[pass.CoveredProviders++];
					for (var y = rect.Y + bi.Dimensions.Y - 1; y < rect.Y + rect.H; y++)
						for (var x = rect.X + bi.Dimensions.X - 1; x < rect.X + rect.W; x++)
							pass.Covered.Add(new CPos(x, y));
				}

				KeepPendingAnywhere(queue, item, BuildingType.Building);
				return true;
			}

			bool Legal(CPos c)
			{
				if (!EngineLegal(c, actor, bi, queue.Actor) || baseBuilder.PlacementMasked(item.Item, c)
					|| !SpaceGapOk(actor, bi, c) || BaseBuilderBotModuleCA.CrawlFootprintBlocked(law.CrawlPlannedFootprintCells, bi, c))
					return false;

				foreach (var tile in bi.Tiles(c))
					if (LostHere(tile) || p1ThreatProviders.MergedThreatAt(tile) > 0)
						return false;

				var exits = actor.TraitInfos<ExitInfo>();
				return !exits.Any() || exits.Any(e => world.Map.Contains(c + e.ExitCell)
					&& !world.ActorMap.GetActorsAt(c + e.ExitCell).Any(a => a.Info.HasTraitInfo<BuildingInfo>()));
			}

			var budget = deadline ? 0 : CrawlGrant();
			while (pass.Provider < pass.Rects.Count && budget-- > 0)
			{
				var rect = pass.Rects[pass.Provider];
				if (pass.Cells == null)
				{
					var aim = pass.Goals.Length == 0 ? baseBuilder.CrawlHome : pass.Goals[0].Cell;
					pass.Cells = new ulong[rect.Count];
					for (var k = 0; k < rect.Count; k++)
						pass.Cells[k] = CrawlSpreadCA.Key(new CPos(rect.X + k % rect.W, rect.Y + k / rect.W), aim, bi.Dimensions, 0);

					Array.Sort(pass.Cells);
				}

				if (pass.Offset >= rect.Count)
				{
					pass.Provider++;
					pass.Cells = null;
					pass.Offset = 0;
					continue;
				}

				var c = CrawlSpreadCA.CellOf(pass.Cells[pass.Offset++]);
				if (!pass.Tested.Add(c) || !Legal(c))
					continue;

				var size = bi.Dimensions;
				var bounds = new PlaceAnywhereCA.Rect(c.X, c.Y, size.X, size.Y);
				var gap = CrawlSpreadCA.FreeGap(bounds, pass.Own, reach);
				var field = 0;
				long gain = 0;
				for (var i = 0; i < pass.Goals.Length; i++)
				{
					var goal = pass.Goals[i];
					var delta = CrawlSpreadCA.Length(goal.Before) - CrawlSpreadCA.Length(CrawlSpreadCA.DistanceSq(bounds, goal.Cell));
					if (i == 0 || delta > gain)
					{
						field = i;
						gain = delta;
					}

					if (gain > 0)
						break;
				}

				var added = 0;
				for (var y = c.Y - reach; y < c.Y + size.Y + reach; y++)
					for (var x = c.X - reach; x < c.X + size.X + reach; x++)
					{
						var t = new CPos(x, y);
						if ((pass.Goals.Length == 0 || BuildForwardCA.Toward(t, pass.Goals[field]))
							&& !pass.Covered.Contains(t) && world.Map.Contains(t) && CrawlSpreadCA.DistanceSq(bounds, t) > 0
							&& bi.TerrainTypes.Contains(world.Map.GetTerrainInfo(t).Type))
							added++;
					}

				var score = BuildForwardCA.Score(field, added, gap, gain);
				if (pass.Best == null || score.CompareTo(pass.Score) > 0)
				{
					pass.Score = score;
					pass.Best = c;
#if CAMEO_DEV_LOGGING
					pass.Target = field;
#endif
				}
			}

			if (pass.Provider < pass.Rects.Count && !deadline)
			{
				KeepPendingAnywhere(queue, item, BuildingType.Building);
				return true;
			}

			pass.Complete = true;
			if (pass.Best is not CPos site || !Legal(site))
				return false;

			DropPendingAnywhere(queue);
			PlaceAnywhereReset();
			lastFrontBackPick = null;
			demandAdvisedDefense = false;
			crawlHoldPlacing = true;
			try
			{
				active = FinishReadyPlacement(bot, queue, item, actor, null, BuildingType.Building,
					site, 0, orderString, false, false, 0, false);
#if CAMEO_DEV_LOGGING
				var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
				if (sink?.Enabled == true)
				{
					var target = pass.Goals.Length == 0 ? (CPos?)null : pass.Goals[pass.Target].Cell;
					sink.Commit(BotDecisionLine.Begin("build_forward", world.WorldTick, "base_builder")
						.Int("seat", Array.IndexOf(world.Players, player)).Str("item", item.Item).Int("x", site.X).Int("y", site.Y)
						.Bool("deadline", deadline).Int("step_us", (int)(System.Diagnostics.Stopwatch.GetElapsedTime(started).Ticks / 10))
						.Int("area_gain", pass.Score.Area).Int("gap", pass.Score.Gap).Int("distance_gain_x16", (int)pass.Score.Gain)
						.Int("field_x", target?.X ?? -1).Int("field_y", target?.Y ?? -1).Bool("active", active)
						.Str("reason", pass.Score.Area > 0 ? "gain" : pass.Score.Gain > 0 ? "no_new_terrain" : pass.Provider < pass.Rects.Count ? "deadline" : "no_safe_gain"));
				}
#endif
			}
			finally
			{
				crawlHoldPlacing = false;
			}

			return true;
		}
	}
}
