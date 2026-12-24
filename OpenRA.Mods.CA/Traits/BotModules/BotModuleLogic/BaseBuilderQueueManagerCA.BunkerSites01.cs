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
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>Traverses the standard placement rectangles in order of distance to the known front.</summary>
	public sealed class BunkerSiteSearchCA
	{
		readonly record struct Row(int X, int Y, int Left, int Right, int Direction);
		readonly PriorityQueue<Row, (long Distance, int Y, int X)> rows = new();
		readonly HashSet<CPos> seen = new();
		readonly CPos aim;

		public BunkerSiteSearchCA(IEnumerable<PlaceAnywhereCA.Rect> domain, CPos aim)
		{
			this.aim = aim;
			foreach (var rect in domain)
			{
				if (rect.W <= 0 || rect.H <= 0)
					continue;

				var right = rect.X + rect.W - 1;
				var x = Math.Clamp(aim.X, rect.X, right);
				for (var y = rect.Y; y < rect.Y + rect.H; y++)
					Add(new Row(x, y, rect.X, right, 0));
			}
		}

		void Add(Row row)
		{
			if (row.X >= row.Left && row.X <= row.Right)
				rows.Enqueue(row, ((new CPos(row.X, row.Y) - aim).LengthSquared, row.Y, row.X));
		}

		public bool Complete => rows.Count == 0;

		public static bool AimNeedsRestart(CPos previous, CPos current) => (previous - current).LengthSquared > 36;

		public CPos? Next()
		{
			if (!rows.TryDequeue(out var row, out _))
				return null;

			if (row.Direction <= 0)
				Add(row with { X = row.X - 1, Direction = -1 });
			if (row.Direction >= 0)
				Add(row with { X = row.X + 1, Direction = 1 });

			var cell = new CPos(row.X, row.Y);
			return seen.Add(cell) ? cell : null;
		}

		public static void AddHalo(HashSet<CPos> halo, IEnumerable<CPos> footprint)
		{
			foreach (var tile in footprint)
				for (var dy = -1; dy <= 1; dy++)
					for (var dx = -1; dx <= 1; dx++)
						halo.Add(tile + new CVec(dx, dy));
		}
	}

	partial class BaseBuilderQueueManagerCA
	{
		const int BunkerFrontWaitTicks = 75;
		const int BunkerReadyDeadlineTicks = 750;
		const int BunkerInputRefreshTicks = 25;

		sealed class BunkerReadySites(int readyAt)
		{
			public readonly int ReadyAt = readyAt;
			public BunkerSiteSearchCA Search;
			public CPos? Fallback;
			public CPos Aim;
			public int LastCancel = -1;
			public int LastInputs = -1;
			public readonly HashSet<CPos> Spacing = new();
			public readonly List<(WPos Centre, int Range, bool Static)> Support = [];
			public readonly List<WPos> Objectives = [];
		}

		readonly ConditionalWeakTable<ProductionItem, BunkerReadySites> bunkerReadySites = new();
		readonly HashSet<CPos> liveBunkerSpacing = new();

		void BunkerSpacing(ProductionItem item, HashSet<CPos> spacing)
		{
			spacing.Clear();
			baseBuilder.AddBunkerSiteIntents(item, spacing);
			foreach (var actor in world.ActorsHavingTrait<AttackGarrisoned>())
				if (actor.IsInWorld && !actor.IsDead && actor.Owner == player
					&& BotBunkerRule.CrewSite(world.Map.Rules, actor.Info)
					&& actor.Info.TraitInfoOrDefault<BuildingInfo>() is { } building)
					BunkerSiteSearchCA.AddHalo(spacing, building.Tiles(actor.Location));
		}

		void BunkerSiteInputs(ProductionItem item, BunkerReadySites pass, IBotExpansionTargetProvider law)
		{
#if CAMEO_DEV_LOGGING
			using var refreshed = SmartCost.Span("bunker_inputs");
#endif
			BunkerSpacing(item, pass.Spacing);
			pass.Support.Clear();
			foreach (var actor in world.ActorsHavingTrait<AttackBase>())
			{
				if (!actor.IsInWorld || actor.IsDead || actor.Owner != player)
					continue;

				var range = 0;
				foreach (var attack in actor.TraitsImplementing<AttackBase>())
					if (!attack.IsTraitDisabled && !attack.IsTraitPaused)
						foreach (var arm in attack.Armaments)
							if (!arm.IsTraitDisabled && !arm.IsTraitPaused)
								range = Math.Max(range, arm.MaxRange().Length);

				if (range > 0)
					pass.Support.Add((actor.CenterPosition, range, actor.Info.HasTraitInfo<BuildingInfo>()));
			}

			pass.Objectives.Clear();
			foreach (var cell in new[] { law?.FrontDefenceCell, law?.RefineryClaimFieldCenter, law?.CrawlTargetEdge, law?.CrawlFrontierAnchor })
			{
				if (!cell.HasValue)
					continue;

				AddBunkerObjective(pass, world.Map.CenterOfCell(cell.Value));
			}

			foreach (var building in playerBuildings ?? Array.Empty<Actor>())
				if (building.IsInWorld && !building.IsDead && baseBuilder.Info.RefineryTypes.Contains(building.Info.Name))
					AddBunkerObjective(pass, building.CenterPosition);
		}

		static void AddBunkerObjective(BunkerReadySites pass, WPos point)
		{
			if (!pass.Support.Any(cover => cover.Static && BunkerCovers(cover.Centre, cover.Range, point))
				&& !pass.Objectives.Contains(point))
				pass.Objectives.Add(point);
		}

		static bool BunkerCovers(WPos source, int range, WPos target)
		{
			var delta = target - source;
			return (long)delta.X * delta.X + (long)delta.Y * delta.Y <= (long)range * range;
		}

		BunkerSiteSearchCA NewBunkerSearch(ActorInfo actor, BuildingInfo footprint, CPos aim)
		{
			var rba = actor.TraitInfoOrDefault<RequiresBuildableAreaInfo>();
			var adjacent = rba?.Adjacent ?? 2;
			var rects = PlaceAnywhereProviders().Select(provider =>
			{
				var size = provider.Info.TraitInfoOrDefault<BuildingInfo>()?.Dimensions ?? new CVec(1, 1);
				return PlaceAnywhereCA.CandidateRect(provider.Location.X, provider.Location.Y, size.X, size.Y,
					footprint.Dimensions.X, footprint.Dimensions.Y, adjacent);
			}).ToList();

			if (rba == null)
			{
				var bounds = world.Map.Bounds;
				rects.Add(new PlaceAnywhereCA.Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
			}

			return new BunkerSiteSearchCA(rects, aim);
		}

		bool TryBunkerSite(IBot bot, ProductionQueue queue, ProductionItem item, ActorInfo actor, out CPos? location)
		{
#if CAMEO_DEV_LOGGING
			using var visit = SmartCost.Visit(player, "bunker_site");
			using var search = SmartCost.Span("bunker_search");
#endif
			location = null;
			var now = world.WorldTick;
			var pass = bunkerReadySites.GetValue(item, _ => new BunkerReadySites(now));
			if (pass.LastCancel >= 0 && now - pass.LastCancel < 30)
				return false;
			if (now - pass.ReadyAt >= BunkerReadyDeadlineTicks)
				return CancelBunkerSite(bot, queue, item, pass);
			if (paStepTick == now || DeferPlaceAnywhereStep(queue))
				return false;

			var footprint = actor.TraitInfo<BuildingInfo>();
			var super = BotBunkerRule.SeatTag(actor) != null || actor.TraitInfos<BuildableInfo>().Any(b => b.BuildLimit == 1);
			var deadline = now - pass.ReadyAt >= BunkerFrontWaitTicks;
			if (pass.LastInputs < 0 || now - pass.LastInputs >= BunkerInputRefreshTicks)
			{
#if CAMEO_DEV_LOGGING
				using var lane = SmartCost.Span("bunker_lane");
#endif
				var law = baseBuilder.RefineryLawProvider();
				var front = law?.CrawlFrontierAnchor ?? player.HomeLocation;
				var enemy = ObservedCrawlLane(world.Map.CenterOfCell(front));
				var aim = enemy ?? law?.FrontDefenceCell ?? law?.CrawlTargetEdge ?? front;
				if (pass.Search == null || BunkerSiteSearchCA.AimNeedsRestart(pass.Aim, aim))
				{
					pass.Aim = aim;
					pass.Fallback = null;
					pass.Search = NewBunkerSearch(actor, footprint, aim);
				}

				BunkerSiteInputs(item, pass, law);
				pass.LastInputs = now;
			}

			bool Legal(CPos cell, HashSet<CPos> spacing) => EngineLegal(cell, actor, footprint, queue.Actor)
				&& !baseBuilder.FragileRearRefinerySpace(actor, cell)
				&& !footprint.Tiles(cell).Any(spacing.Contains)
				&& !baseBuilder.PlacementMasked(item.Item, cell, footprint, defenseProvider, out _);

			bool CanIssue(CPos cell)
			{
#if CAMEO_DEV_LOGGING
				using var issue = SmartCost.Span("bunker_issue_check");
#endif
				BunkerSpacing(item, liveBunkerSpacing);
				var legal = Legal(cell, liveBunkerSpacing);
				if (!legal)
				{
					pass.Spacing.Clear();
					pass.Spacing.UnionWith(liveBunkerSpacing);
				}

				return legal;
			}

			if (super && deadline && pass.Fallback is { } fallback)
			{
				if (CanIssue(fallback))
				{
					location = fallback;
					return true;
				}

				pass.Fallback = null;
			}

			var range = BotBunkerRule.CrewSiteRange(world.Map.Rules, actor);
			var homeDistance = (player.HomeLocation - pass.Aim).LengthSquared;
			NotePlaceAnywhereStep();
			var budget = CrawlGrant();
			for (var i = 0; i < budget && !pass.Search.Complete; i++)
			{
				if (pass.Search.Next() is not { } cell || !Legal(cell, pass.Spacing))
					continue;

				var centre = world.Map.CenterOfCell(cell);
				// The priority queue puts the closest still-legal cell to the known front first.
				// A covered super defence can go there immediately. Its unprotected fallback waits briefly.
				if (super)
				{
					pass.Fallback ??= cell;
					if (deadline || (cell - pass.Aim).LengthSquared < homeDistance
						&& pass.Support.Any(cover => BunkerCovers(cover.Centre, cover.Range, centre)))
					{
						if (CanIssue(cell))
						{
							location = cell;
							return true;
						}

						if (pass.Fallback == cell)
							pass.Fallback = null;

						return false;
					}
				}
				else if (pass.Objectives.Any(point => BunkerCovers(centre, range, point)))
				{
					if (CanIssue(cell))
						location = cell;

					return location.HasValue;
				}
			}

			if (!pass.Search.Complete || super && pass.Fallback.HasValue && !deadline)
				return false;

			return CancelBunkerSite(bot, queue, item, pass);
		}

		bool CancelBunkerSite(IBot bot, ProductionQueue queue, ProductionItem item, BunkerReadySites pass)
		{
			var now = world.WorldTick;
			if (pass.LastCancel < 0)
			{
				baseBuilder.NoteBunkerSiteMiss(item.Item);
				PlaceAnywhereLog("bunker_no_strategic_cell", item.Item, null, false);
			}

			pass.LastCancel = now;
			var cancelTarget = BaseBuilderQueueEvalCA.CancelBindTarget(queue.AllQueued(), i => i.Item, item.Item, item);
			NotePendingTerminal(queue, cancelTarget, item.Item, BotQueueTransitionKind.Cancelled,
				BotQueueTransitionReason.BunkerNoStrategicCell, BotQueueCancellationClass.Production);
			bot.QueueOrder(Order.CancelProduction(queue.Actor, item.Item, 1));
			return false;
		}
	}
}
