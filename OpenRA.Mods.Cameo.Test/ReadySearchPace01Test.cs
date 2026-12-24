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

using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class ReadySearchPace01Test
	{
		[Test]
		public void OldestThenProducer()
		{
			Assert.That(ReadyPaceCA.Earlier(10, 9, 20, 1), Is.True);
			Assert.That(ReadyPaceCA.Earlier(20, 1, 10, 9), Is.False);
			Assert.That(ReadyPaceCA.Earlier(20, 1, 20, 9), Is.True);
		}

		[Test]
		public void TwoNearestGrantsKeepTheFirstWinner()
		{
			var cells = Enumerable.Range(0, 65).Select(i => new CPos(i, 0)).ToArray();
			var first = CrawlHoldCA.Scan(cells, 0, 32, c => c.X >= 45, _ => false);
			var second = CrawlHoldCA.Scan(cells, first.Next, 32, c => c.X >= 45, _ => false);
			Assert.That(first.Found, Is.Null);
			Assert.That(second.Found, Is.EqualTo(new CPos(45, 0)));
			Assert.That(CrawlHoldCA.Scan(cells, 0, ReadyPaceCA.LegalBudget, c => c.X >= 45, _ => false).Found, Is.EqualTo(second.Found));
			var visits = Enumerable.Range(1, 8).First(v => ReadyPaceCA.Finish(v * 12, 12, 75));
			Assert.That(visits, Is.EqualTo(5));
			Assert.That(ReadyPaceCA.Finish(73, 1, 75), Is.False);
			Assert.That(ReadyPaceCA.Finish(74, 1, 75), Is.True);
			// Three bounded provider chunks and the recorded sort, allowing one spill.
			var left = ReadyPaceCA.ListBudget;
			foreach (var charge in new[] { 4096, 4096, 256, 2022 })
			{
				if (charge > left)
				{
					visits++;
					left = ReadyPaceCA.ListBudget;
				}

				left -= charge;
			}

			Assert.That(visits * 12, Is.LessThanOrEqualTo(75));
		}
	}
}
