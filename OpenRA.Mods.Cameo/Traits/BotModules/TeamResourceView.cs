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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// BOT-WORLD-MODEL-01 step 5 slice 8a-4 (row fog_resource_view): the world-aware host of the team's ore table. It owns the world-free <see cref="TeamResourceBoard"/>, the list of the team's bots, the one
	/// shim to the resource layer and the shroud, and the per-region view cache. One per team (<c>TeamBrain.Board&lt;TeamResourceView&gt;()</c>).
	/// Fog honesty: the table is seeded from the AUTHORED map (the public start state; read at the first join, in the bot's WorldLoaded, when the layer holds exactly that), and afterwards a cell's live value is read ONLY
	/// after some living member's shroud shows the cell now (the board's Sweep order: test first, value second). The resource layer's CellChanged event only marks a cell dirty; it never carries a value.
	/// </summary>
	internal sealed class TeamResourceView
	{
		/// <summary>Cells one sweep may visit (a perf budget, not a behaviour number).</summary>
		public const int SweepBudget = 512;

		readonly TeamResourceBoard board = new();
		readonly List<OpenRA.Player> members = new();
		readonly Dictionary<ResourceMapBotModule, RegionCache> caches = new();
		readonly Func<CPos, bool> seenNow;
		readonly Func<CPos, (string Type, int Amount)> live;
		World world;
		IResourceLayer layer;
		bool started;
#if CAMEO_DEV_LOGGING
		int lastTotalsLogTick = -600;
#endif

		sealed class RegionCache
		{
			public int Generation = -1;
			public int[] RefreshTick = Array.Empty<int>();
			public IndiceResourceView[] View = Array.Empty<IndiceResourceView>();
		}

		/// <summary>Slice 8b follow-up: a cell's believed ore changed (see TeamResourceBoard.BeliefChanged).</summary>
		public event Action<CPos> BeliefChanged
		{
			add => board.BeliefChanged += value;
			remove => board.BeliefChanged -= value;
		}

		public TeamResourceView()
		{
			seenNow = SeenNow;
			live = Live;
		}

		internal TeamResourceBoard Table => board;

		/// <summary>
		/// A bot of the team joins (in its WorldLoaded, which the world loads AFTER the world actor's traits, so the resource layer holds the authored start state). The first join seeds the table
		/// from that state and subscribes to the layer's change event: all of it at load time, never in a game tick. Idempotent.
		/// </summary>
		public void Join(OpenRA.Player player)
		{
			if (player == null || members.Contains(player))
				return;

			members.Add(player);
			if (started)
				return;

			started = true;
			world = player.World;
			layer = world.WorldActor.TraitOrDefault<IResourceLayer>();
			if (layer == null)
				return;

			board.Seed(Authored());
			layer.CellChanged += OnCellChanged;
		}

		bool SeenNow(CPos cell)
		{
			foreach (var m in members)
				if (m.WinState == WinState.Undefined && m.Shroud.IsVisible(cell))
					return true;

			return false;
		}

		(string Type, int Amount) Live(CPos cell)
		{
			var c = layer.GetResource(cell);
			return (c.Type, c.Density);
		}

		void OnCellChanged(CPos cell, string type) => board.MarkDirty(cell);

		IEnumerable<(CPos Cell, string Type, int Amount)> Authored()
		{
			foreach (var cell in world.Map.AllCells)
			{
				var c = layer.GetResource(cell);
				if (c.Type != null && c.Density > 0)
					yield return (cell, c.Type, c.Density);
			}
		}

		/// <summary>The team's once-per-tick pass (the first bot to ask does it). False = the map has no resource layer or no bot joined.</summary>
		bool Serve(int tick)
		{
			if (layer == null)
				return false;

			board.Sweep(tick, SweepBudget, seenNow, live);
#if CAMEO_DEV_LOGGING
			// DEV row, read-only: no decision reads it. The board's counters, one line per 600 ticks per team.
			if (tick - lastTotalsLogTick >= 600)
			{
				lastTotalsLogTick = tick;
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"TEAM-RESOURCE totals tick={tick} members={members.Count} cells={board.Count} generation={board.Generation} dirty_queued={board.DirtyQueued} dirty_overflows={board.DirtyOverflows} full_refusals={board.FullRefusals}");
			}
#endif
			return true;
		}

		/// <summary>
		/// What the team remembers about the valuable ore of region <paramref name="index"/> of <paramref name="map"/>, over the same cells the engine scans for that region (the annulus around the region centre).
		/// Recomputed only when the engine refreshed the region again (its LastRefreshTick) or the grid changed: the same cadence and cell count as the engine's own region refresh, so no new spike class.
		/// False when there is no layer, no grid or no such region.
		/// </summary>
		public bool TryIndiceView(ResourceMapBotModule map, int index, int tick, out IndiceResourceView view)
		{
			view = default;
			if (map == null || !map.IsReady || !Serve(tick))
				return false;

			var indice = map.GetIndice(index);
			if (indice == null)
				return false;

			var length = map.GetIndicesLength();
			if (!caches.TryGetValue(map, out var cache))
				caches[map] = cache = new RegionCache();

			if (cache.Generation != map.Generation || cache.RefreshTick.Length != length)
			{
				cache.Generation = map.Generation;
				cache.RefreshTick = Enumerable.Repeat(-2, length).ToArray();
				cache.View = new IndiceResourceView[length];
			}

			if (cache.RefreshTick[index] != indice.LastRefreshTick)
			{
				var valuable = map.Info.ValuableResourceTypes;
				var cells = world.Map.FindTilesInAnnulus(indice.IndiceCenter, 0, map.GetIndiceScanRadius());
				var s = board.Summarize(cells, tick, t => t != null && valuable.Contains(t));
				cache.View[index] = new IndiceResourceView(s.Cells, s.Amount, s.Centre, s.OldestAgeTicks, s.AnyNeverSeen, s.EverCells, s.OldestEverAgeTicks);
				cache.RefreshTick[index] = indice.LastRefreshTick;
			}

			view = cache.View[index];
			return true;
		}

		/// <summary>
		/// The ore of one cell as the team can know it now: live (type, density) when some living member sees the cell this tick, tested first; else the remembered record (type null, amount 0 = none known).
		/// True while the view serves. This is the only live read outside the authored seed and the sweep, and it sits behind <see cref="SeenNow"/>.
		/// </summary>
		public bool TryNow(CPos cell, int tick, out string type, out int amount)
		{
			type = null;
			amount = 0;
			if (!Serve(tick))
				return false;

			if (SeenNow(cell))
			{
				var c = layer.GetResource(cell);
				type = c.Type;
				amount = c.Density;
				return true;
			}

			board.TryAt(cell, tick, out type, out amount, out _);
			return true;
		}

		public IKnownHarvesterOre HarvesterOre(int tick) => Serve(tick) ? board : null;

		/// <summary>True while the view serves (a layer exists); the remembered record of the cell is then in the out values (type null and amount 0 = no ore known there). False = the view does not serve: the caller keeps the live layer.</summary>
		public bool TryAt(CPos cell, int tick, out string type, out int amount, out int ageTicks)
		{
			type = null;
			amount = 0;
			ageTicks = 0;
			if (!Serve(tick))
				return false;

			board.TryAt(cell, tick, out type, out amount, out ageTicks);
			return true;
		}
	}
}
