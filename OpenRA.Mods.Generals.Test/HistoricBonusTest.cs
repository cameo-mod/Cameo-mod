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

using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	[TestFixture]
	public sealed class HistoricBonusTest
	{
		[Test]
		public void TheThirdCloseShellInThreeSecondsStartsIt()
		{
			var hits = new List<(int, WPos)>();
			Assert.That(GeneralsHistoricRules.Completes(hits, 0, new WPos(0, 0, 0), 90, 683, 3), Is.False);
			Assert.That(GeneralsHistoricRules.Completes(hits, 10, new WPos(100, 0, 0), 90, 683, 3), Is.False);
			Assert.That(GeneralsHistoricRules.Completes(hits, 20, new WPos(0, 100, 0), 90, 683, 3), Is.True);

			// the memory is cleared, so the next shell starts counting again
			Assert.That(hits, Is.Empty);
			Assert.That(GeneralsHistoricRules.Completes(hits, 21, new WPos(0, 0, 0), 90, 683, 3), Is.False);
		}

		[Test]
		public void FarOrOldShellsDoNotCount()
		{
			var hits = new List<(int, WPos)>();
			GeneralsHistoricRules.Completes(hits, 0, new WPos(0, 0, 0), 90, 683, 3);
			GeneralsHistoricRules.Completes(hits, 10, new WPos(0, 0, 0), 90, 683, 3);
			Assert.That(GeneralsHistoricRules.Completes(hits, 20, new WPos(5000, 0, 0), 90, 683, 3), Is.False);

			// the first two are older than 3 s
			Assert.That(GeneralsHistoricRules.Completes(hits, 101, new WPos(0, 0, 0), 90, 683, 3), Is.False);
		}
	}
}
