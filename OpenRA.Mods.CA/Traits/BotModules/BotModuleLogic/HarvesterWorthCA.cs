#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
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
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// ENEMY-HARVESTER-VALUE-01 (USER 12-23: harvesters are compared by value, never by number). The worth of a group of harvesters in thousandths of one
	/// standard harvester: its summed price over the standard price of the loaded rules. A harvester of the standard price is worth 1000, so every threshold,
	/// weight and learned value that was set per harvester keeps its meaning. A refinery keeps its two points.
	/// </summary>
	public static class HarvesterWorthCA
	{
		/// <summary>The worth of one harvester of the standard price.</summary>
		public const int One = 1000;

		const int RefineryPoints = 2;

		// A guard against overflow only: a million standard harvesters.
		const long MaxWorth = 1000L * 1000 * 1000;

		/// <summary>The standard price: the middle price of the buildable harvester types of the loaded rules. Slaves are not bought, so they do not set it.</summary>
		public static int StandardPrice(Ruleset rules) => StandardPrice(rules.Actors.Values
			.Where(info => HarvesterProducersCA.CountsAsHarvester(info) && info.HasTraitInfo<BuildableInfo>())
			.Select(info => info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0));

		/// <summary>The middle price (the lower one of an even number), so a few new or repriced types do not move it. No priced type = the price of a harvester without one.</summary>
		public static int StandardPrice(IEnumerable<int> prices)
		{
			var sorted = prices.Where(price => price > 0).Order().ToArray();
			return sorted.Length == 0 ? HarvesterValueDemandCA.UnpricedValue : sorted[(sorted.Length - 1) / 2];
		}

		/// <summary>The worth of harvesters with this summed price.</summary>
		public static int Worth(long value, int standardPrice) =>
			(int)Math.Min(MaxWorth, Math.Max(0, value) * One / Math.Max(1, standardPrice));

		/// <summary>The economy in thousandths of a point: the harvesters' worth plus two points per refinery.</summary>
		public static int Economy(int harvesterWorth, int refineries) => harvesterWorth + refineries * RefineryPoints * One;

		/// <summary>Whole economy points, rounded half up like the mean over the enemies.</summary>
		public static int Points(int economy) => (economy + One / 2) / One;

		/// <summary>One side's whole economy points: its harvesters by worth, or by number while the row is off (worth below 0).</summary>
		public static int Points(int harvesters, int harvesterWorth, int refineries) => harvesterWorth >= 0
			? Points(Economy(harvesterWorth, refineries)) : harvesters + refineries * RefineryPoints;
	}
}
