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
		sealed record Offer(string Name, int Cost, bool Eligible);

		[TestCase(false)]
		[TestCase(true)]
		public void FullOfferSelectionMatchesCostThenOrdinalName(bool includeExtremeCost)
		{
			var offers = new[]
			{
				new Offer("rejected", int.MinValue, false),
				new Offer("z", 0, true),
				new Offer("a", 0, true),
				new Offer("A", 0, true),
				new Offer("A", 0, true),
				new Offer("expensive", int.MaxValue, true),
				new Offer("extreme", int.MinValue, includeExtremeCost)
			};
			var legacy = offers.Where(offer => offer.Eligible)
				.OrderBy(offer => offer.Cost).ThenBy(offer => offer.Name, StringComparer.Ordinal).First();
			var selected = McvRebuildCA.SelectOffer(offers, true,
				static (offer, requireEligible) => !requireEligible || offer.Eligible ? (offer.Name, offer.Cost) : null);

			Assert.That(selected, Is.SameAs(legacy), "the first object wins an exact tie");
		}
	}
}
