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
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// BWM step 5 slice 8b (row fog_resource_sites): the resource layer as a bot may read it. <c>GetResource</c> answers from the team's ore view (live where a team member sees the cell now, else what the team
	/// remembers) while the row is armed and the view serves; in every other case, and for every other member, it is the live layer. One wrapper at the base builder's layer field covers the queue managers,
	/// the refinery site search and the static placement helpers that receive that field.
	/// </summary>
	public sealed class FogResourceLayer : IResourceLayer
	{
		readonly IResourceLayer live;
		readonly Player player;
		readonly Func<bool> armed;
		IBotTeamMemory seam;
		bool seamResolved;

		public FogResourceLayer(IResourceLayer live, Player player, Func<bool> armed)
		{
			this.live = live;
			this.player = player;
			this.armed = armed;
		}

		event Action<CPos, string> IResourceLayer.CellChanged
		{
			add => live.CellChanged += value;
			remove => live.CellChanged -= value;
		}

		ResourceLayerContents IResourceLayer.GetResource(CPos cell)
		{
			if (armed())
			{
				if (!seamResolved)
				{
					seam = player.PlayerActor.TraitsImplementing<IBotTeamMemory>().FirstOrDefault();
					seamResolved = true;
				}

				if (seam != null && seam.TryResourceTypeNow(cell, out var type, out var amount))
					return type == null || amount <= 0 ? ResourceLayerContents.Empty : new ResourceLayerContents(type, (byte)Math.Min(255, amount));
			}

			return live.GetResource(cell);
		}

		byte IResourceLayer.GetMaxDensity(string resourceType) => live.GetMaxDensity(resourceType);

		bool IResourceLayer.CanAddResource(string resourceType, CPos cell, byte amount) => live.CanAddResource(resourceType, cell, amount);

		int IResourceLayer.AddResource(string resourceType, CPos cell, byte amount) => live.AddResource(resourceType, cell, amount);

		int IResourceLayer.RemoveResource(string resourceType, CPos cell, byte amount) => live.RemoveResource(resourceType, cell, amount);

		void IResourceLayer.ClearResources(CPos cell) => live.ClearResources(cell);

		bool IResourceLayer.IsVisible(CPos cell) => live.IsVisible(cell);

		bool IResourceLayer.IsEmpty => live.IsEmpty;

		IResourceLayerInfo IResourceLayer.Info => live.Info;
	}
}
