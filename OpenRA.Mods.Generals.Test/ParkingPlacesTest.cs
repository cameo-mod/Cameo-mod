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

using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>Zero Hour asks for a parking place with every aircraft ordered (ProductionUpdate.cpp 248-249), so only as many are built as find one.</summary>
	[TestFixture]
	public sealed class ParkingPlacesTest
	{
		[TestCase(1, 0, 4, 1)]
		[TestCase(5, 0, 4, 4)]
		[TestCase(5, 3, 4, 1)]
		[TestCase(5, 4, 4, 0)]
		[TestCase(5, 0, 8, 5)]
		[TestCase(5, 9, 4, 0)]
		[TestCase(1, 0, 0, 0)]
		public void OnlyTheAircraftThatFindAPlaceAreBuilt(int asked, int used, int capacity, int built)
		{
			Assert.That(ParkingProductionQueue.PlacesFor(asked, used, capacity), Is.EqualTo(built));
		}
	}
}
