#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenRA.Activities;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public sealed partial class HarvRegionOrders
	{
		const string SetFalling = "BotHarvRegionFalling";
		const string Withdraw = "BotHarvWithdraw";
		internal const int MaxWithdrawRoute = 128;

		bool IHarvestRegionPolicy.AllowsDock(Actor truck, CPos cell) =>
			!AppliesTo(truck) || state.AllowsDock(RegionAt(cell), truck.World.WorldTick);

		internal static Order FallingOrder(Actor player, int region, int end) =>
			new(SetFalling, player, false) { TargetString = region.ToString(CultureInfo.InvariantCulture), ExtraData = (uint)end };

		internal static Order WithdrawOrder(Actor player, Actor truck, int region, Actor dock, IReadOnlyList<CPos> route, int end) =>
			new(Withdraw, player, Target.FromActor(truck), false)
			{
				ExtraData = (uint)end,
				TargetString = region.ToString(CultureInfo.InvariantCulture) + ";" +
					(dock?.ActorID ?? 0).ToString(CultureInfo.InvariantCulture) + ";" +
					string.Join(",", route.Select(c => c.Bits.ToString(CultureInfo.InvariantCulture))),
			};

		internal static bool InDockSequence(Actor truck)
		{
			for (var activity = truck.CurrentActivity; activity != null; activity = activity.ChildActivity)
				if (activity is GenericDockSequence)
					return true;

			return false;
		}

		void ResolveWithdrawal(Actor self, Order order)
		{
			if (regions == null || !self.Owner.IsBot || self != self.Owner.PlayerActor || self.Owner.WinState != WinState.Undefined
				|| order.Target.Type != TargetType.Actor || order.TargetString is not { Length: > 0 and <= 1700 })
				return;

			var truck = order.Target.Actor;
			if (truck.Owner != self.Owner || !truck.IsInWorld || truck.IsDead || !AppliesTo(truck)
				|| truck.TraitOrDefault<Harvester>() is not { IsTraitDisabled: false }
				|| truck.OccupiesSpace is not Mobile { IsTraitDisabled: false, IsTraitPaused: false } mobile || InDockSequence(truck))
				return;

			var parts = order.TargetString.Split(';');
			var now = self.World.WorldTick;
			if (parts.Length != 3 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var region)
				|| region >= regions.HarvestRegionCount || order.ExtraData <= now || order.ExtraData != FallingEnds(region)
				|| RegionAt(truck.Location) != region || !uint.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var dockId))
				return;

			var route = ReadWithdrawRoute(parts[2], c => self.World.Map.Contains(c) && c.Layer == mobile.ToCell.Layer);
			if (route == null || Array.IndexOf(route, mobile.ToCell) < 0 || !mobile.CanStayInCell(route[^1]))
				return;

			var host = dockId == 0 ? null : self.World.GetActorById(dockId);
			var client = truck.TraitOrDefault<DockClientManager>();
			var endpoint = route[^1];
			var dock = host?.TraitsImplementing<IDockHost>().FirstOrDefault(d =>
				d.IsEnabledAndInWorld && self.World.Map.CellContaining(d.DockPosition) == endpoint);
			var policy = (IHarvestRegionPolicy)this;
			if (dockId != 0 && (host == null || host.Owner != self.Owner || client == null || dock == null
				|| !client.CanDockAt(host, dock, false, true) || !policy.AllowsDock(truck, endpoint)))
				return;

			truck.QueueActivity(false, mobile.MoveTo(check =>
			{
				if (truck.Owner != self.Owner || self.World.WorldTick >= order.ExtraData)
					return (false, []);

				if (mobile.ToCell == endpoint)
					return (true, []);

				var start = Array.IndexOf(route, mobile.ToCell);
				if (start < 0 || !mobile.CanEnterCell(route[start + 1], check: check))
					return (false, []);

				var remaining = new List<CPos>(route.Length - start);
				for (var i = route.Length - 1; i >= start; i--)
					remaining.Add(route[i]);

				return (false, remaining);
			}));

			if (dock != null)
				truck.QueueActivity(new CallFunc(() =>
				{
					if (truck.Owner == self.Owner && truck.Location == endpoint && host.IsInWorld && !host.IsDead
						&& host.Owner == self.Owner && dock.IsEnabledAndInWorld && policy.AllowsDock(truck, endpoint))
						truck.QueueActivity(new MoveToDock(truck, host, dock, ignoreOccupancy: true));
				}));
		}

		public static CPos[] ReadWithdrawRoute(string cells, Func<CPos, bool> legal)
		{
			var words = cells.Split(',');
			if (words.Length < 2 || words.Length > MaxWithdrawRoute)
				return null;

			var route = new CPos[words.Length];
			var seen = new HashSet<CPos>();
			for (var i = 0; i < words.Length; i++)
			{
				if (!int.TryParse(words[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var bits))
					return null;

				var cell = new CPos(bits);
				if (!legal(cell) || !seen.Add(cell) || i > 0 && !Util.AreAdjacentCells(route[i - 1], cell))
					return null;

				route[i] = cell;
			}

			return route;
		}
	}
}
