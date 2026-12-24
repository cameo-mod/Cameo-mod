#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion


using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class RefineryBeforeTechHoldTest
	{
		[Test]
		public void ANewClaimCannotRenewAnExpiredBuildingDeadline()
		{
			var hold = new RefineryBeforeTechHold();
			Assert.That(hold.Blocks("factory", 300, 1200), Is.True);
			Assert.That(hold.Blocks("factory", 1300, 2400), Is.True);
			Assert.That(hold.Blocks("factory", 1500, 2400), Is.False);
			Assert.That(hold.Blocks("factory", 2000, 1200), Is.False);
			Assert.That(hold.Blocks("radar", 2000, 1200), Is.True);
		}

		[Test]
		public void OnlyThatPlacedItemStartsANewBudget()
		{
			var hold = new RefineryBeforeTechHold();
			Assert.That(hold.Blocks("factory", 0, 1200), Is.True);
			Assert.That(hold.Blocks("factory", 1200, 1200), Is.False);
			hold.ItemPlaced("refinery");
			Assert.That(hold.Blocks("factory", 1300, 1200), Is.False);
			hold.ItemPlaced("factory");
			Assert.That(hold.Blocks("factory", 1400, 1200), Is.True);
			Assert.That(hold.Blocks("factory", 2600, 1200), Is.False);
		}
	}
}
