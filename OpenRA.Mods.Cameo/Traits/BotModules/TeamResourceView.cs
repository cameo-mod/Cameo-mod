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
	/// Fog honesty: the table is seeded from the AUTHORED map (the public start state; read at the first serve, tick 1 or later, when the layer holds exactly that), and afterwards a cell's live value is read ONLY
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

		sealed class RegionCache
		{
			public int Generation = -1;
			public int[] RefreshTick = Array.Empty<int>();
			public IndiceResourceView[] View = Array.Empty<IndiceResourceView>();
		}

		public TeamResourceView()
		{
			seenNow = SeenNow;
			live = Live;
		}

		internal TeamResourceBoard Table => board;

		/// <summary>A bot of the team joins (at world load). Idempotent.</summary>
		public void Join(OpenRA.Player player)
		{
			if (player != null && !members.Contains(player))
				members.Add(player);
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

		/// <summary>The team's once-per-tick pass (the first bot to ask does it). False = the map has no resource layer or the table was never started.</summary>
		bool Serve(int tick)
		{
			if (!started)
			{
				if (members.Count == 0)
					return false;

				started = true;
				world = members[0].World;
				layer = world.WorldActor.TraitOrDefault<IResourceLayer>();
				if (layer == null)
					return false;

				board.Seed(Authored());
				layer.CellChanged += OnCellChanged;
			}

			if (layer == null)
				return false;

			board.Sweep(tick, SweepBudget, seenNow, live);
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
				cache.View[index] = new IndiceResourceView(s.Cells, s.Amount, s.Centre, s.OldestAgeTicks, s.AnyNeverSeen);
				cache.RefreshTick[index] = indice.LastRefreshTick;
			}

			view = cache.View[index];
			return true;
		}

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
