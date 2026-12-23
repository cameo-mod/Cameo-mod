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
	public sealed class RiderChangeTest
	{
		[Test]
		public void OnlyOneStaysInTheSaddle()
		{
			// a rider who may ride takes the seat: the one before him (index 0) gets off
			Assert.That(GeneralsRiderRules.GetsOff(true, 2), Is.EqualTo(0));

			// alone on an empty cycle nobody has to get off
			Assert.That(GeneralsRiderRules.GetsOff(true, 1), Is.Null);

			// a soldier who may not ride gets off himself, whether or not a rider is there
			Assert.That(GeneralsRiderRules.GetsOff(false, 2), Is.EqualTo(1));
			Assert.That(GeneralsRiderRules.GetsOff(false, 1), Is.EqualTo(1));
		}
	}
}
