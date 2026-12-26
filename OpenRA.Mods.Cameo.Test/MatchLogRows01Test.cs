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
using System.Text.Json;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// MATCH_LOG_ROWS_01 (DEV log only): the pure rules and the JSON of the match-regression log fields
	// (rows R50, R51, R54, R55, R56, R64, R65, R66, R67b of MATCH_REGRESSION_LIST_ORCH).
	[TestFixture]
	public sealed class MatchLogRows01Test
	{
		[TestCase(5, 0, 0)]
		[TestCase(5, 5, 1)]
		[TestCase(0, 5, 2)]
		[TestCase(-5, 5, 3)]
		[TestCase(-5, 0, 4)]
		[TestCase(-5, -5, 5)]
		[TestCase(0, -5, 6)]
		[TestCase(5, -5, 7)]
		[TestCase(10, 3, 0)]
		[TestCase(10, 5, 1)]
		[TestCase(0, 0, -1)]
		public void SectorNamesTheSideOfTheBase(int dx, int dy, int expected)
		{
			Assert.That(EngagementDetail.Sector(dx, dy), Is.EqualTo(expected));
		}

		static void Step(EngagementMotion m, int tick, params (uint Id, int X, int Y)[] units)
		{
			m.Begin(tick);
			foreach (var u in units)
				m.Add(u.Id, u.X, u.Y);
			m.End();
		}

		[Test]
		public void MotionCountsATurnBackInsideTheWindow()
		{
			var m = new EngagementMotion();
			Step(m, 0, (1, 10, 10), (2, 10, 12));
			Step(m, 50, (1, 14, 10), (2, 14, 12));
			Step(m, 100, (1, 18, 10), (2, 18, 12));
			Step(m, 150, (1, 13, 10), (2, 13, 12));
			Step(m, 200, (1, 14, 10), (2, 14, 12));
			Assert.That(m.DirectionFlips, Is.EqualTo(1));
			Assert.That(m.PursuitCellsMax, Is.EqualTo(8));
		}

		[Test]
		public void MotionIgnoresASlowTurnAndARightAngle()
		{
			var slow = new EngagementMotion();
			Step(slow, 0, (1, 10, 10));
			Step(slow, 50, (1, 14, 10));
			Step(slow, 50 + EngagementDetail.FlipWindowTicks + 1, (1, 10, 10));
			Assert.That(slow.DirectionFlips, Is.EqualTo(0));

			var corner = new EngagementMotion();
			Step(corner, 0, (1, 0, 0));
			Step(corner, 50, (1, 4, 0));
			Step(corner, 100, (1, 4, 4));
			Assert.That(corner.DirectionFlips, Is.EqualTo(0));
			Assert.That(corner.PursuitCellsMax, Is.EqualTo(5));
		}

		[Test]
		public void MotionIgnoresAUnitThatJoinsOrLeaves()
		{
			// Units 1 and 2 walk east. Unit 3 joins far to the west (the plain centroid would jump back), then unit 1 is gone.
			var m = new EngagementMotion();
			Step(m, 0, (1, 10, 10), (2, 10, 12));
			Step(m, 50, (1, 14, 10), (2, 14, 12));
			Step(m, 100, (1, 18, 10), (2, 18, 12), (3, 0, 10));
			Step(m, 150, (2, 22, 12), (3, 0, 10));
			Assert.That(m.DirectionFlips, Is.EqualTo(0));
			Assert.That(m.PursuitCellsMax, Is.EqualTo(10));

			// A unit that was away for one sample does not count on its return either.
			Step(m, 200, (2, 26, 12), (3, 0, 10), (1, 0, 0));
			Assert.That(m.DirectionFlips, Is.EqualTo(0));
		}

		[Test]
		public void OverkillIsTheDamageBeyondTheHealthLeft()
		{
			Assert.That(EngagementDetail.Overkill(100, 30), Is.EqualTo(70));
			Assert.That(EngagementDetail.Overkill(100, 150), Is.EqualTo(0));
			Assert.That(EngagementDetail.Overkill(100, -5), Is.EqualTo(100));
			Assert.That(EngagementDetail.OverkillMilli(70, 700), Is.EqualTo(100));
			Assert.That(EngagementDetail.OverkillMilli(0, 0), Is.EqualTo(0));
			Assert.That(EngagementDetail.OverkillMilli(5000, 1000), Is.EqualTo(1000));
		}

		[Test]
		public void VictimRolePutsTheHarvesterFirst()
		{
			Assert.That(EngagementDetail.VictimRole(true, false, false, null), Is.EqualTo("harvester"));
			Assert.That(EngagementDetail.VictimRole(false, true, true, null), Is.EqualTo("defence"));
			Assert.That(EngagementDetail.VictimRole(false, false, true, null), Is.EqualTo("building"));
			Assert.That(EngagementDetail.VictimRole(false, false, false, "frontline"), Is.EqualTo("frontline"));
			Assert.That(EngagementDetail.VictimRole(false, false, false, null), Is.EqualTo("unclassified"));
		}

		static EngagementHeader Header(string kind) => new()
		{
			GameUid = "g", MapUid = "m", Player = "Multi0", BotType = "genericbot", Faction = "td_gdi", Personality = "rush",
			CloseReason = "quiet", EndTick = 300, Kind = kind, OwnBaseX = 30, OwnBaseY = 30
		};

		static EngagementState State() => new()
		{
			Id = 3, StartTick = 100, EventCount = 1, SumX = 40, SumY = 41, OwnLostUnitValue = 400, OwnLostUnits = 2,
			EnemyKilledUnitValue = 900, EnemyKilledUnits = 3, FirstOwnHurtTick = 100, FirstOwnMobileDealtTick = 160,
			SeenStart = new EngagementSeen { Tick = 100 }, SeenEnd = new EngagementSeen { Tick = 300 }
		};

		[Test]
		public void RecordCarriesTheMeasuredFields()
		{
			var s = State();
			s.VictimRole = "harvester";
			s.OwnHarvesterHurtEvents = 4;
			s.DeployableUnits = 4;
			s.DeployedUnits = 1;
			s.Motion = new EngagementMotion();
			Step(s.Motion, 0, (1, 10, 10));
			Step(s.Motion, 50, (1, 14, 10));
			Step(s.Motion, 100, (1, 9, 10));
			s.TargetHp = new Dictionary<uint, int> { [7] = 0, [8] = 40 };
			s.DealtDamage = 1000;
			s.OverkillDamage = 250;

			// A harvester hit away from the base is a "field" fight and still gets its answer time.
			using var doc = JsonDocument.Parse(EngagementRecord.BuildEngagement(Header("field"), s));
			var root = doc.RootElement;
			Assert.That(root.GetProperty("victim_role").GetString(), Is.EqualTo("harvester"));
			Assert.That(root.GetProperty("response").GetProperty("response_ticks").GetInt32(), Is.EqualTo(60));
			var t = root.GetProperty("tactics");
			Assert.That(t.GetProperty("own_harvester_hurt_events").GetInt32(), Is.EqualTo(4));
			Assert.That(t.GetProperty("deployable_units").GetInt32(), Is.EqualTo(4));
			Assert.That(t.GetProperty("deployed_units").GetInt32(), Is.EqualTo(1));
			Assert.That(t.GetProperty("direction_flips").GetInt32(), Is.EqualTo(1));
			Assert.That(t.GetProperty("pursuit_cells_max").GetInt32(), Is.EqualTo(4));
			Assert.That(t.GetProperty("targets_damaged").GetInt32(), Is.EqualTo(2));
			Assert.That(t.GetProperty("targets_killed").GetInt32(), Is.EqualTo(3));
			Assert.That(t.GetProperty("overkill_milli").GetInt32(), Is.EqualTo(250));
		}

		[Test]
		public void RecordMarksUnmeasuredFields()
		{
			using var doc = JsonDocument.Parse(EngagementRecord.BuildEngagement(Header("field"), State()));
			var root = doc.RootElement;
			Assert.That(root.GetProperty("victim_role").GetString(), Is.EqualTo(""));
			Assert.That(root.TryGetProperty("response", out _), Is.False);
			var t = root.GetProperty("tactics");
			Assert.That(t.GetProperty("deployable_units").GetInt32(), Is.EqualTo(-1));
			Assert.That(t.GetProperty("deployed_units").GetInt32(), Is.EqualTo(-1));
			Assert.That(t.GetProperty("direction_flips").GetInt32(), Is.EqualTo(-1));
			Assert.That(t.GetProperty("pursuit_cells_max").GetInt32(), Is.EqualTo(-1));
			Assert.That(t.GetProperty("targets_damaged").GetInt32(), Is.EqualTo(-1));
			Assert.That(t.GetProperty("overkill_milli").GetInt32(), Is.EqualTo(-1));
		}

		[Test]
		public void CoverLineIsValidJson()
		{
			var line = EngagementRecord.BuildCover(Header("field"), 2, 1,
				new[] { 0, 600, 0, 0, 1200, 0, 0, 0 }, new[] { 0, 1, 0, 0, 2, 0, 0, 0 },
				new[] { 0, 0, 9, 0, 0, 0, 0, 0 }, new[] { 0, 0, 4100, 0, 0, 0, 0, 0 });
			Assert.That(line, Does.EndWith("}\n"));
			using var doc = JsonDocument.Parse(line);
			var root = doc.RootElement;
			Assert.That(root.GetProperty("schema").GetString(), Is.EqualTo("engagement/2"));
			Assert.That(root.GetProperty("record").GetString(), Is.EqualTo("defence_cover"));
			Assert.That(root.GetProperty("record_id").GetString(), Is.EqualTo("g|Multi0|c2"));
			Assert.That(root.GetProperty("seat").GetString(), Is.EqualTo("Multi0"));
			Assert.That(root.GetProperty("tick").GetInt32(), Is.EqualTo(300));
			Assert.That(root.GetProperty("bases").GetInt32(), Is.EqualTo(1));
			Assert.That(root.GetProperty("radius_cells").GetInt32(), Is.EqualTo(EngagementDetail.CoverRadiusCells));
			Assert.That(root.GetProperty("defence_value").GetString(), Is.EqualTo("0,600,0,0,1200,0,0,0"));
			Assert.That(root.GetProperty("defence_count").GetString(), Is.EqualTo("0,1,0,0,2,0,0,0"));
			Assert.That(root.GetProperty("enemy_hits").GetString(), Is.EqualTo("0,0,9,0,0,0,0,0"));
			Assert.That(root.GetProperty("last_hit_tick").GetString(), Is.EqualTo("0,0,4100,0,0,0,0,0"));
		}

		[Test]
		public void GarrisonLineIsValidJson()
		{
			var g = new EngagementGarrison { Id = 77, Name = "bunker", X = 12, Y = 13, Passengers = 5, Ports = 5, Stationed = 3 };
			g.Fired.Add(1);
			g.Fired.Add(2);
			g.Fired.Add(2);
			var line = EngagementRecord.BuildGarrison(Header("defend"), State(), g);
			Assert.That(line, Does.EndWith("}\n"));
			using var doc = JsonDocument.Parse(line);
			var root = doc.RootElement;
			Assert.That(root.GetProperty("record").GetString(), Is.EqualTo("garrison_fire"));
			Assert.That(root.GetProperty("record_id").GetString(), Is.EqualTo("g|Multi0|3|g77"));
			Assert.That(root.GetProperty("engagement_id").GetInt32(), Is.EqualTo(3));
			Assert.That(root.GetProperty("start_tick").GetInt32(), Is.EqualTo(100));
			Assert.That(root.GetProperty("tick").GetInt32(), Is.EqualTo(300));
			Assert.That(root.GetProperty("kind").GetString(), Is.EqualTo("defend"));
			Assert.That(root.GetProperty("actor").GetString(), Is.EqualTo("bunker"));
			Assert.That(root.GetProperty("actor_id").GetInt32(), Is.EqualTo(77));
			Assert.That(root.GetProperty("cell").GetString(), Is.EqualTo("12,13"));
			Assert.That(root.GetProperty("passengers").GetInt32(), Is.EqualTo(5));
			Assert.That(root.GetProperty("fire_ports").GetInt32(), Is.EqualTo(5));
			Assert.That(root.GetProperty("stationed").GetInt32(), Is.EqualTo(3));
			Assert.That(root.GetProperty("passengers_fired").GetInt32(), Is.EqualTo(2));
		}

		[Test]
		public void RouteThreatIsTheWorstCellOfTheRoute()
		{
			var route = new[] { new CPos(1, 1), new CPos(2, 1), new CPos(3, 1) };
			Assert.That(RaidRoute.MaxThreat(route, c => c.X == 2 ? 900 : 100), Is.EqualTo(900));
			Assert.That(RaidRoute.MaxThreat(new CPos[0], c => 500), Is.EqualTo(-1));
		}

		[Test]
		public void SaleIsARemovalDuringTheSellActivity()
		{
			Assert.That(PlayerTelemetryMath.IsSale("Sell", "removed"), Is.True);
			Assert.That(PlayerTelemetryMath.IsSale("Sell", "killed"), Is.False);
			Assert.That(PlayerTelemetryMath.IsSale("Transform", "removed"), Is.False);
			Assert.That(PlayerTelemetryMath.IsSale(null, "removed"), Is.False);
			Assert.That(PlayerTelemetryMath.HpMilli(250, 1000), Is.EqualTo(250));
			Assert.That(PlayerTelemetryMath.HpMilli(2000, 1000), Is.EqualTo(1000));
			Assert.That(PlayerTelemetryMath.HpMilli(0, 0), Is.EqualTo(1000));
		}
	}
}
