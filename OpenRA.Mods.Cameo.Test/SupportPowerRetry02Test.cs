#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class SupportPowerRetry02Test
	{
		[TestCase(true, true, false, 17885)]
		[TestCase(false, true, false, 18146)]
		[TestCase(true, false, false, 18146)]
		[TestCase(true, true, true, 18146)]
		public void OnlyAffordableStaleVisibleSearchesSkipTheWait(bool best, bool affordable, bool ignoreVisibility, int next) =>
			Assert.That(new SupportPowerSliceBotModule.RetryWindow<int>().RetryAfterMiss(1, 17885, 261, best, affordable, ignoreVisibility), Is.EqualTo(next));

		[Test]
		public void ConsecutiveMissWaitsAndFoundRunResetsOnlyItsPower()
		{
			var retries = new SupportPowerSliceBotModule.RetryWindow<int>();
			int Miss(int power, int now) => retries.RetryAfterMiss(power, now, 261, true, true, false);

			Assert.That(Miss(1, 17885), Is.EqualTo(17885));
			Assert.That(Miss(2, 17885), Is.EqualTo(17885));
			Assert.That(Miss(1, 17897), Is.EqualTo(18158));
			Assert.That(Miss(1, 18158), Is.EqualTo(18158));
			retries.Reset(1); // Found.
			Assert.That(Miss(1, 19000), Is.EqualTo(19000));
			Assert.That(Miss(2, 19000), Is.EqualTo(19261));
		}
	}
}
