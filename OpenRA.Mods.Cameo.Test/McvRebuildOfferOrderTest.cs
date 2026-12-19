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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class McvRebuildOfferOrderTest
	{
		[TestCase(0, "z", 1, "a")]
		[TestCase(1, "z", 0, "a")]
		[TestCase(1, "A", 1, "a")]
		[TestCase(1, "a", 1, "A")]
		[TestCase(1, "a", 1, "a")]
		[TestCase(int.MinValue, "z", int.MaxValue, "a")]
		public void OfferRankingMatchesCostThenOrdinalName(int cost, string name, int previousCost, string previousName)
		{
			var offers = new[] { (Cost: previousCost, Name: previousName, Later: false), (Cost: cost, Name: name, Later: true) };
			var legacy = offers.OrderBy(offer => offer.Cost).ThenBy(offer => offer.Name, StringComparer.Ordinal).First().Later;

			Assert.That(McvRebuildCA.PreferOffer(cost, name, previousCost, previousName), Is.EqualTo(legacy));
		}
	}
}
