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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class AirDropFlight01Test
	{
		[Test]
		public void ClearEndpointsDoNotHideAnInteriorBattery()
		{
			var from = new CPos(1, 1);
			var to = new CPos(9, 1);
			Assert.That(DropLegCA.Clear(from, to, p => p.X == 5 ? 1 : 0), Is.False);
			Assert.That(DropLegCA.Clear(from, to, _ => 0), Is.True);
			Assert.That(DropLegCA.Clear(from, to, p => p.X < 3 ? 1 : 0, true), Is.True);
			Assert.That(DropLegCA.Clear(from, to, p => p.X < 3 || p.X == 7 ? 1 : 0, true), Is.False);
			Assert.That(DropLegCA.Clear(from, to, _ => 1, true), Is.False);
			Assert.That(DropLegCA.Clear(from, to, p => p.X == 5 ? -1 : 0), Is.False);
		}

		[Test]
		public void AbortBudget()
		{
			Assert.That(DropLegCA.WaitLoaded(1, false), Is.True);
			Assert.That(DropLegCA.WaitLoaded(2, false), Is.True);
			Assert.That(DropLegCA.WaitLoaded(3, false), Is.False);
			Assert.That(DropLegCA.WaitLoaded(1, true), Is.False);
		}

		[Test]
		public void BothSidesOfASlopedLegAreChecked()
		{
			var a = new CPos(-4, -4);
			var b = new CPos(4, 0);
			Assert.That(DropLegCA.Clear(a, b, p => p == new CPos(-3, -4) ? 1 : 0), Is.False);
			Assert.That(DropLegCA.Clear(b, a, p => p == new CPos(-3, -3) ? 1 : 0), Is.False);
		}
	}
}
