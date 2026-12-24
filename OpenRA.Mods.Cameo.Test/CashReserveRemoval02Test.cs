#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License as
 * published by the Free Software Foundation, either version 3 of the
 * License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class CashReserveRemoval02Test
	{
		[TestCase(0)]
		[TestCase(999)]
		[TestCase(1499)]
		[TestCase(1999)]
		public void ProgressiveStartsKeepNoBankFloor(int bank) =>
			Assert.That(CashLedger.AdmitWithoutSaving(false, bank, 2400), Is.True);

		[TestCase(-1, 0, true)]
		[TestCase(0, 1000, false)]
		[TestCase(999, 1000, false)]
		[TestCase(1000, 1000, true)]
		public void UpfrontStartsUseTheActualPrice(int bank, int price, bool admitted) =>
			Assert.That(CashLedger.AdmitWithoutSaving(true, bank, price), Is.EqualTo(admitted));
	}
}
