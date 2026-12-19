#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class EngineerSafetyRankOrderTest
	{
		[Test]
		public void ScoreSortMatchesStableDescendingLinqOrder()
		{
			var ranks = new[] { 8d, 3d, double.NaN, 8d, double.PositiveInfinity, 3d, 0d, -0d }
				.Select((score, ordinal) => (Score: score, Ordinal: ordinal)).ToArray();
			var original = ranks.OrderByDescending(rank => rank.Score).Select(rank => rank.Ordinal).ToArray();

			Array.Sort(ranks, static (left, right) =>
				EngineerBotModule.CompareSafetyRank(left.Score, left.Ordinal, right.Score, right.Ordinal));

			Assert.That(ranks.Select(rank => rank.Ordinal), Is.EqualTo(original));
		}
	}
}
