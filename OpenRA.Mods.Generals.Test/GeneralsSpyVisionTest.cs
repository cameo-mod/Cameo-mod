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
	[TestFixture]
	public class GeneralsSpyVisionTest
	{
		[Test]
		public void WithoutAnIntervalItIsAlwaysOn()
		{
			Assert.That(GeneralsSpyVision.IsOn(0, 0, 0), Is.True);
			Assert.That(GeneralsSpyVision.IsOn(100000, 0, 0), Is.True);
		}

		[Test]
		public void WithAnIntervalItWaitsFirstThenRepeats()
		{
			Assert.That(GeneralsSpyVision.IsOn(0, 7200, 600), Is.False);
			Assert.That(GeneralsSpyVision.IsOn(7199, 7200, 600), Is.False);
			Assert.That(GeneralsSpyVision.IsOn(7200, 7200, 600), Is.True);
			Assert.That(GeneralsSpyVision.IsOn(7799, 7200, 600), Is.True);
			Assert.That(GeneralsSpyVision.IsOn(7800, 7200, 600), Is.False);
			Assert.That(GeneralsSpyVision.IsOn(15000, 7200, 600), Is.True);
		}
	}
}
