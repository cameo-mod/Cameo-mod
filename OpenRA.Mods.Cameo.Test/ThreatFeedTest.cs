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
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class ThreatFeedTest
	{
		static RegionMemory.Region Region(int army, int defence, int antiAir, bool seen, int lastSeen)
		{
			return new RegionMemory.Region { ArmyValue = army, DefenceValue = defence, AntiAirValue = antiAir, EverSeen = seen, LastSeenTick = lastSeen };
		}

		static ThreatFieldCore.Input Source()
		{
			return new ThreatFieldCore.Input
			{
				Ground = new[] { 10, 10, 10 },
				Air = new int[3],
				Staleness = new int[3],
				Neighbours = i => new List<int>(),
				// A positive horizon: a fresh sighting (staleness 0) publishes its own value. DecayTicks 0 means fully stale at once, which publishes the history (0).
				DecayTicks = 7500,
			};
		}

		[Test]
		public void FillSumsTheTablesAsTheInfluenceLayerDoes()
		{
			var a = new[] { Region(10, 5, 3, true, 100), Region(0, 0, 0, false, 0) };
			var b = new[] { Region(20, 0, 7, true, 140) };
			var ground = new int[2];
			var air = new int[2];
			var staleness = new int[2];
			ThreatFeed.Fill(2, new List<RegionMemory.Region[]> { a, b }, false, 150, 2500, ground, air, staleness);

			Assert.That(ground[0], Is.EqualTo(35), "army + defence over both tables: 15 + 20");
			Assert.That(air[0], Is.EqualTo(10), "anti-air: 3 + 7");
			Assert.That(staleness[0], Is.EqualTo(50), "the stalest seen table: 150 - 100");
		}

		[Test]
		public void MissingRegionIsNeverSeen()
		{
			var a = new[] { Region(10, 5, 3, true, 100), Region(0, 0, 0, false, 0) };
			var b = new[] { Region(20, 0, 7, true, 140) };
			var ground = new int[2];
			var air = new int[2];
			var staleness = new int[2];
			ThreatFeed.Fill(2, new List<RegionMemory.Region[]> { a, b }, false, 150, 2500, ground, air, staleness);

			Assert.That(staleness[1], Is.EqualTo(150 + 2500), "an unseen region and a table with no such index are never-seen");
			Assert.That(ground[1], Is.EqualTo(0));
		}

		[Test]
		public void ArmyOnlyFeedTakesTheArmyValueOnly()
		{
			var a = new[] { Region(10, 5, 3, true, 100), Region(0, 0, 0, false, 0) };
			var b = new[] { Region(20, 0, 7, true, 140) };
			var ground = new int[2];
			var air = new int[2];
			var staleness = new int[2];
			ThreatFeed.Fill(2, new List<RegionMemory.Region[]> { a, b }, true, 150, 2500, ground, air, staleness);

			Assert.That(ground[0], Is.EqualTo(30), "army only: 10 + 20");
			Assert.That(air[0], Is.EqualTo(0), "the army-only feed has no air");
		}

		[Test]
		public void NoTablesIsNeverSeen()
		{
			var ground = new int[1];
			var air = new int[1];
			var staleness = new int[1];
			ThreatFeed.Fill(1, new List<RegionMemory.Region[]>(), false, 150, 2500, ground, air, staleness);

			Assert.That(staleness[0], Is.EqualTo(150 + 2500));
			Assert.That(ground[0], Is.EqualTo(0));
		}

		[Test]
		public void BoardCallsItsSourceOnlyAtCycleStart()
		{
			var board = new TeamThreatBoard();
			var calls = 0;
			ThreatFieldCore.Input Counted()
			{
				calls++;
				return Source();
			}

			var done = false;
			for (var k = 0; k < 20 && !done; k++)
				done = board.Publish(0, 0, 1, Counted, 1);

			Assert.That(done, Is.True, "the cycle completes");
			Assert.That(calls, Is.EqualTo(1), "the input is built once per cycle, not per page");
			Assert.That(board.ThreatAt(1, false), Is.EqualTo(10));
		}

		[Test]
		public void BoardServesOnlyWhenItCoversEveryKnownEnemy()
		{
			Assert.That(ThreatFeed.CoversEveryEnemy(new[] { "a", "b" }, new[] { "a" }), Is.True);
			Assert.That(ThreatFeed.CoversEveryEnemy(new[] { "a" }, new[] { "a", "b" }), Is.False, "an uncovered enemy: fail closed");
			Assert.That(ThreatFeed.CoversEveryEnemy(new string[0], new string[0]), Is.True, "no enemies: nothing to fall back for");
		}
	}
}
