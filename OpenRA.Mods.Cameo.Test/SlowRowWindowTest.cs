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
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// LAG-PROBE-01 R3: the slow-row budget rolls per 300-tick window. The old lifetime cap of 200 rows per bot was used up by tick 4440 of the
	// 2026-12-10 playtest (1 378 later rows lost).
	[TestFixture]
	public sealed class SlowRowWindowTest
	{
		// M5D-LOG-ROOM-01: the close rule of the plan row asks for every bot call of 5 ms or more. The build 4 3v4 had at most 16 logged per bot and window.
		[Test]
		public void CallsAtTheFiveMillisecondLineHaveRoomApartFromSmallerOnes()
		{
			Assert.That(SlowRowWindow.BigUs, Is.EqualTo(5000));
			var w = new SlowRowWindow();
			for (var i = 0; i < 100; i++)
				w.Admit(20, 4999);

			for (var i = 0; i < 60; i++)
				Assert.That(w.Admit(21, 5000), Is.True, "5 ms row " + i);

			Assert.That(w.Dropped, Is.EqualTo(100 - SlowRowWindow.SmallCap), "only smaller rows were dropped");
		}

		[Test]
		public void TheSeventeenthSmallRowInAWindowIsDropped()
		{
			var w = new SlowRowWindow();
			for (var i = 0; i < SlowRowWindow.SmallCap; i++)
				Assert.That(w.Admit(100 + i, 3000), Is.True, "small row " + i);

			Assert.That(w.Admit(200, 3000), Is.False, "the 17th small row in the window");
			Assert.That(w.Admitted, Is.EqualTo(SlowRowWindow.SmallCap));
			Assert.That(w.Dropped, Is.EqualTo(1));
		}

		[Test]
		public void BigRowsHaveABudgetOfTheirOwn()
		{
			var w = new SlowRowWindow();
			for (var i = 0; i < SlowRowWindow.SmallCap + 5; i++)
				w.Admit(10, 2500);

			Assert.That(w.Admit(11, SlowRowWindow.BigUs), Is.True, "a 5 ms row is admitted although the small budget is used up");
			for (var i = 1; i < SlowRowWindow.BigCap; i++)
				Assert.That(w.Admit(12, 50000), Is.True, "big row " + i);

			Assert.That(w.Admit(13, 50000), Is.False, "one big row over the budget");
			Assert.That(w.Admit(13, SlowRowWindow.BigUs - 1), Is.False, "4.999 ms is still a small row, and the small budget is used up");
		}

		[Test]
		public void ANewWindowRestoresBothBudgets()
		{
			var w = new SlowRowWindow();
			for (var i = 0; i < 40; i++)
			{
				w.Admit(0, 3000);
				w.Admit(0, 20000);
			}

			Assert.That(w.Admit(299, 3000), Is.False, "tick 299 is still window 0");
			Assert.That(w.Admit(300, 3000), Is.True, "tick 300 opens window 1");
			Assert.That(w.Admit(300, 20000), Is.True, "and its big budget");
		}

		[Test]
		public void ALateSpikeIsLoggedAsSurelyAsAnEarlyOne()
		{
			// 62 windows (about 18 600 ticks) with 40 small calls each: every window admits its 16, so the last window is not starved.
			var w = new SlowRowWindow();
			for (var window = 0; window < 62; window++)
			{
				var admitted = 0;
				for (var i = 0; i < 40; i++)
					if (w.Admit(window * SlowRowWindow.WindowTicks + i, 2500))
						admitted++;

				Assert.That(admitted, Is.EqualTo(SlowRowWindow.SmallCap), "window " + window);
			}

			Assert.That(w.Admitted, Is.EqualTo(62 * SlowRowWindow.SmallCap));
			Assert.That(w.Dropped, Is.EqualTo(62 * (40 - SlowRowWindow.SmallCap)));
			Assert.That(w.Admit(18700, 120000), Is.True, "a 120 ms call at tick 18 700");
		}

		[Test]
		public void TheRowCountPerWindowIsBounded()
		{
			var w = new SlowRowWindow();
			for (var i = 0; i < 1000; i++)
				w.Admit(i % SlowRowWindow.WindowTicks, i % 2 == 0 ? 2500 : 30000);

			Assert.That(w.Admitted, Is.EqualTo(SlowRowWindow.SmallCap + SlowRowWindow.BigCap));
			Assert.That(w.Admitted + w.Dropped, Is.EqualTo(1000));
		}
	}
}
