#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class CrawlFieldLookaheadTest
	{
		[Test]
		public void NearbyFieldsCanShareTheFirstExpansion()
		{
			var isolated = new ExpansionPlannerBotModule.FieldScore(0, new CPos(100, 100), 0, 3, 0, 0, 100);
			var approach = new ExpansionPlannerBotModule.FieldScore(1, new CPos(10, 10), 0, 3, 0, 0, 95);
			var neighbor = new ExpansionPlannerBotModule.FieldScore(2, new CPos(10, 12), 0, 5, 0, 0, 90);

			Assert.That(CrawlFieldLookahead.First([isolated, approach, neighbor], 4, 3)?.Index, Is.EqualTo(1));
			Assert.That(CrawlFieldLookahead.First([isolated, neighbor], 4, 3)?.Index, Is.EqualTo(0));
		}

		[TestCase(0, false, false, true)]
		[TestCase(2, false, false, false)]
		[TestCase(2, true, true, false)]
		[TestCase(2, true, false, true)]
		public void OnlyLocalOrAlreadyReachableUnreservedFieldsEnterThePlan(
			int hops, bool inShortRange, bool reserved, bool expected)
		{
			Assert.That(CrawlFieldLookahead.Eligible(hops, inShortRange, reserved), Is.EqualTo(expected));
		}

		[TestCase(75, 12, 4, 3, 20)]
		[TestCase(16, 12, 4, 3, 16)]
		public void CrawlRangeStopsBeforeMcvRange(int cap, int reach, int step, int minHops, int expected)
		{
			Assert.That(CrawlFieldLookahead.ShortRange(cap, reach, step, minHops), Is.EqualTo(expected));
		}
	}
}
