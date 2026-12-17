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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class PlaytestRefineryTest
	{
		[Test]
		public void NewFieldDisplacesHomeAndUnclaimedPrefetch()
		{
			var home = new CPos(82, 24);
			var field = new CPos(57, 22);
			Assert.That(RefinerySiteSearchLogic.RefreshForAnchor(field, home, null), Is.True);
			Assert.That(RefinerySiteSearchLogic.RefreshForAnchor(field, null, null), Is.True);
			Assert.That(RefinerySiteSearchLogic.RefreshForAnchor(field, field, null), Is.False);
			Assert.That(RefinerySiteSearchLogic.RefreshForAnchor(field, home, home), Is.True);
			Assert.That(RefinerySiteSearchLogic.RefreshForAnchor(null, field, field), Is.True);
			Assert.That(RefinerySiteSearchLogic.RefreshForAnchor(field, home, field, true), Is.True);
			Assert.That(RefinerySiteSearchLogic.RefreshForAnchor(field, home, field), Is.False);
			Assert.That(RefinerySiteSearchLogic.RefreshForAnchor(null, home, null), Is.False);
		}

		[Test]
		public void RandomSitesRequireNearbyResources()
		{
			Assert.That(RefinerySiteSearchLogic.AdmitSample(1), Is.True);
			Assert.That(RefinerySiteSearchLogic.AdmitSample(2), Is.True);
			Assert.That(RefinerySiteSearchLogic.AdmitSample(3), Is.False);
			Assert.That(RefinerySiteSearchLogic.AdmitSample(int.MaxValue), Is.False);
		}
	}
}
