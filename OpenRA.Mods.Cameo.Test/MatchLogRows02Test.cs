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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// MATCH_LOG_ROWS_02 (DEV log only): the pure rules behind the rows for R21 (refinery placed off its best site) and R23 (kept refinery ground touched).
	[TestFixture]
	public sealed class MatchLogRows02Test
	{
		static readonly CVec BoxMin = new(-1, -1);
		static readonly CVec BoxMax = new(3, 3);

		static RefSiteProtectCA OneSite(CPos site)
		{
			var p = new RefSiteProtectCA();
			p.AddSites([site], BoxMin, BoxMax);
			return p;
		}

		[Test]
		public void BestIsMinusOneForAnEmptyList()
		{
			Assert.That(RefSiteProtectCA.Best(new List<RefineryFlushCell>()), Is.EqualTo(-1));
		}

		[Test]
		public void BestTakesTheSmallestGapAndTheFirstOfEquals()
		{
			var legal = new List<RefineryFlushCell>
			{
				new(new CPos(1, 1), 1, false),
				new(new CPos(2, 2), 0, false),
				new(new CPos(3, 3), 0, false),
			};

			Assert.That(RefSiteProtectCA.Best(legal), Is.EqualTo(1));
		}

		[Test]
		public void BestTakesAFallbackSiteOnlyWhenThereIsNoOther()
		{
			var mixed = new List<RefineryFlushCell>
			{
				new(new CPos(1, 1), 0, true),
				new(new CPos(2, 2), 1, false),
			};
			var fallbackOnly = new List<RefineryFlushCell>
			{
				new(new CPos(1, 1), 1, true),
				new(new CPos(2, 2), 0, true),
			};

			Assert.That(RefSiteProtectCA.Best(mixed), Is.EqualTo(1));
			Assert.That(RefSiteProtectCA.Best(fallbackOnly), Is.EqualTo(1));
		}

		[Test]
		public void TouchesNamesSiteRingsOrNothing()
		{
			var p = OneSite(new CPos(10, 10));
			p.AddZone(new HashSet<CPos> { new(40, 40) }, new HashSet<CPos> { new(41, 40) });

			Assert.That(p.Touches([new CPos(9, 9)]), Is.EqualTo(1), "the free cell around the site is kept ground");
			Assert.That(p.Touches([new CPos(13, 13)]), Is.EqualTo(1));
			Assert.That(p.Touches([new CPos(14, 13)]), Is.EqualTo(0));
			Assert.That(p.Touches([new CPos(41, 40)]), Is.EqualTo(2));
			Assert.That(p.Touches([new CPos(20, 20), new CPos(21, 20)]), Is.EqualTo(0));
		}

		[Test]
		public void TouchesStillAnswersWhereTheRuleLetsABuildingPass()
		{
			var p = OneSite(new CPos(10, 10));
			var tiles = new List<CPos> { new(10, 10) };
			Assert.That(p.Blocks(tiles, 100), Is.True);

			// A remembered order on the site: the rule refuses nothing more there, the row must still show the touch.
			p.NoteOrder(new CPos(9, 9), new CPos(13, 13), 100);
			Assert.That(p.Blocks(tiles, 101), Is.False);
			Assert.That(p.Touches(tiles), Is.EqualTo(1));
		}

		[Test]
		public void RefusedCountsTheRefusalsAndClearResetsIt()
		{
			var p = OneSite(new CPos(10, 10));
			p.Blocks([new CPos(10, 10)], 1);
			p.Blocks([new CPos(11, 11)], 1);
			p.Blocks([new CPos(30, 30)], 1);

			Assert.That(p.Checks, Is.EqualTo(3));
			Assert.That(p.Refused, Is.EqualTo(2));

			p.Clear();
			Assert.That(p.Refused, Is.EqualTo(0));
		}

		[Test]
		public void SignatureFollowsTheKeptGround()
		{
			var a = OneSite(new CPos(10, 10));
			var same = OneSite(new CPos(10, 10));
			var moved = OneSite(new CPos(11, 10));
			var empty = new RefSiteProtectCA();

			Assert.That(a.Signature(), Is.EqualTo(same.Signature()));
			Assert.That(a.Signature(), Is.Not.EqualTo(moved.Signature()));
			Assert.That(a.Signature(), Is.Not.EqualTo(empty.Signature()));
		}

		[Test]
		public void KeptGivesTheBoxOfASiteAndNoBoxForRings()
		{
			var p = OneSite(new CPos(10, 10));
			p.AddZone(new HashSet<CPos> { new(40, 40) }, null);

			Assert.That(p.Kept(0, out var rings, out var min, out var max), Is.True);
			Assert.That(rings, Is.False);
			Assert.That(min, Is.EqualTo(new CPos(9, 9)));
			Assert.That(max, Is.EqualTo(new CPos(13, 13)));

			Assert.That(p.Kept(1, out rings, out _, out _), Is.True);
			Assert.That(rings, Is.True);
			Assert.That(p.Kept(2, out _, out _, out _), Is.False);
		}

		[TestCase(10, 10, 10, 10, 0)]
		[TestCase(12, 10, 10, 10, 2)]
		[TestCase(10, 7, 10, 10, 3)]
		[TestCase(8, 15, 10, 10, 5)]
		public void OffIsTheLargerAxisDistance(int px, int py, int sx, int sy, int expected)
		{
			Assert.That(RefSiteProtectCA.Off(new CPos(px, py), new CPos(sx, sy)), Is.EqualTo(expected));
		}
	}
}
