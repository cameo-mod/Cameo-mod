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

using System.Collections.Generic;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class BaseBuilderBotModuleCA
	{
		readonly Dictionary<string, int> bunkerSiteMissUntil = new();
		readonly Dictionary<ProductionItem, (CPos Cell, BuildingInfo Footprint, int Until)> bunkerSiteIntents = new();

		internal bool BunkerSiteRetryHeld(string item) =>
			bunkerSiteMissUntil.TryGetValue(item, out var end) && world.WorldTick < end;

		internal void NoteBunkerSiteMiss(string item) => bunkerSiteMissUntil[item] = world.WorldTick + 1000;

		internal void NoteBunkerSiteIntent(ProductionItem item, ActorInfo actor, CPos cell)
		{
			if (actor.TraitInfoOrDefault<BuildingInfo>() is { } footprint)
				bunkerSiteIntents[item] = (cell, footprint, world.WorldTick + 40);
		}

		internal void AddBunkerSiteIntents(ProductionItem item, HashSet<CPos> occupied)
		{
			foreach (var pair in bunkerSiteIntents)
			{
				if (pair.Value.Until <= world.WorldTick)
					bunkerSiteIntents.Remove(pair.Key);
				else if (!ReferenceEquals(pair.Key, item))
					BunkerSiteSearchCA.AddHalo(occupied, pair.Value.Footprint.Tiles(pair.Value.Cell));
			}
		}
	}
}
