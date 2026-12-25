using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class HarvHitFarGuard01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// The flight's pure choice with plain predicates: a cell is safe unless it is within 4 of the enemy; a cover point is taken as it is when safe.
		static (HarvFleeGoal Goal, int Dock, CPos Cell) Choose(bool loaded, CPos? enemy, CPos[] docks, (CPos Point, bool Guard)[] cover, CPos[] away)
		{
			bool Safe(CPos c) => !enemy.HasValue || !HarvFleeCA.InReach(c, enemy.Value, 4);
			return HarvFleeCA.Choose(loaded, docks, Safe, cover, 8, away, p => Safe(p) ? p : (CPos?)null);
		}

		static readonly CPos Entrance = new(10, 10);
		static readonly CPos Second = new(30, 10);
		static readonly CPos Turret = new(10, 20);
		static readonly CPos Open = new(10, 30);

		[Test]
		public void AnEnemyAtTheRefineryEntranceGivesAnotherGoal()
		{
			var cover = new[] { (Turret, false) };
			Assert.That(Choose(true, null, [Entrance, Second], cover, []), Is.EqualTo((HarvFleeGoal.Dock, 0, Entrance)));
			Assert.That(Choose(true, Entrance, [Entrance, Second], cover, []), Is.EqualTo((HarvFleeGoal.Dock, 1, Second)), "the next refinery");
			Assert.That(Choose(true, Entrance, [Entrance], cover, []), Is.EqualTo((HarvFleeGoal.OwnDefence, -1, Turret)), "no safe refinery: under the own gun");
		}

		[Test]
		public void AnEmptyTruckTakesTheOwnGunOrTheGuardAndReadsNoDock()
		{
			// Reading any dock throws.
			var noDocks = Enumerable.Range(0, 1).Select<int, CPos>(_ => throw new InvalidOperationException("an empty truck asks for no dock"));
			Assert.That(HarvFleeCA.Choose(false, noDocks, _ => true, [(Turret, false)], 8, [Open], p => p).Goal, Is.EqualTo(HarvFleeGoal.OwnDefence));
			Assert.That(HarvFleeCA.Choose(false, noDocks, _ => true, [(Turret, true)], 8, [Open], p => p).Goal, Is.EqualTo(HarvFleeGoal.Guard));
			Assert.That(HarvFleeCA.Choose(false, noDocks, _ => true, [], 8, [Open], p => p), Is.EqualTo((HarvFleeGoal.SafeCell, -1, Open)));
			Assert.That(HarvFleeCA.Choose(false, noDocks, _ => true, [(Second, false), (Turret, false)], 1, [Open], p => p == Turret ? p : (CPos?)null).Goal,
				Is.EqualTo(HarvFleeGoal.Old), "cover points past the try limit are not tested");
		}

		[Test]
		public void WithNoSafeCellTheOldGoalStays()
		{
			var all = new CPos(10, 10);
			Assert.That(HarvFleeCA.Choose(true, [Entrance], _ => false, [(Turret, false)], 8, [all], _ => null).Goal, Is.EqualTo(HarvFleeGoal.Old));
			Assert.That(HarvFleeCA.GoalName(HarvFleeGoal.Old), Is.EqualTo("old_goal"));
		}

		[Test]
		public void AHiddenEnemyChangesNothing()
		{
			// The glue reads the attacker's place and weapons only when this player can see it.
			var row = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.HarvHitFarGuard01.cs");
			Assert.That(row, Does.Contain("attacker.CanBeViewedByPlayer(player) ? attacker : null;"));
			Assert.That(row, Does.Contain("CPos? threat = seen?.Location;"));
			var reader = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.SeenThreats01.cs");
			Assert.That(reader, Does.Contain("a.CanBeViewedByPlayer(player))\n\t\t\t\t\t\tinto.Add(a);"), "the earlier start reads only visible enemies");

			// Against an attacker that is not seen, only weapons that hit a ground unit like the truck make cover.
			Assert.That(row, Does.Contain("var cells = seen != null ? WeaponCells(a, seen) : GroundWeaponCells(a, self);"));
			Assert.That(row, Does.Contain("armament.Weapon.IsValidTarget(types)"));
		}

		[Test]
		public void AStraightLegNeverRunsThroughTheThreat()
		{
			Assert.That(HarvFleeCA.Passes(new CPos(0, 0), new CPos(10, 0), new CPos(5, 1), 3), Is.True);
			Assert.That(HarvFleeCA.Passes(new CPos(0, 0), new CPos(10, 0), new CPos(5, 9), 3), Is.False, "out of reach");
			Assert.That(HarvFleeCA.Passes(new CPos(0, 0), new CPos(-10, 0), new CPos(2, 0), 5), Is.False, "inside its reach and leaving");
			Assert.That(HarvFleeCA.Passes(new CPos(0, 0), new CPos(10, 0), new CPos(12, 0), 3), Is.True, "ends inside its reach");
		}

		[Test]
		public void CoverIsOnTheTrucksSideOfTheGunOrBehindIt()
		{
			var gun = new CPos(10, 10);
			Assert.That(HarvFleeCA.CoverPoint(gun, new CPos(30, 10), null, 8), Is.EqualTo(new CPos(14, 10)));
			Assert.That(HarvFleeCA.CoverPoint(gun, new CPos(30, 10), new CPos(18, 10), 8), Is.EqualTo(new CPos(6, 10)));
			Assert.That(HarvFleeCA.CoverPoint(gun, new CPos(11, 11), null, 8), Is.EqualTo(new CPos(11, 11)), "already well inside the cover");
		}

		[Test]
		public void AwayCellsLeadAwayFromTheThreat()
		{
			Assert.That(HarvFleeCA.AwayCells(new CPos(10, 10), new CPos(7, 10), 8),
				Is.EqualTo(new[] { new CPos(18, 10), new CPos(18, 18), new CPos(18, 2), new CPos(10, 18), new CPos(10, 2) }));
			Assert.That(HarvFleeCA.AwayCells(new CPos(10, 10), new CPos(10, 10), 8), Is.Empty);
		}

		[Test]
		public void ALostHarvesterMarksItsSpotForTheDangerTime()
		{
			var losses = new List<(CPos Cell, int Tick)> { (new CPos(5, 5), 100) };
			Assert.That(HarvFleeCA.NearLoss(new CPos(7, 5), losses, 200, 1500, 3), Is.True);
			Assert.That(HarvFleeCA.NearLoss(new CPos(9, 5), losses, 200, 1500, 3), Is.False);
			Assert.That(HarvFleeCA.NearLoss(new CPos(7, 5), losses, 1700, 1500, 3), Is.False);
		}

		[Test]
		public void TheRouteNeverClosesOnTheAttackerAndLeavesAKnownEnvelope()
		{
			var start = new CPos(10, 10);
			var threat = new CPos(7, 10);
			Assert.That(HarvFleeCA.CellCost(start, start, threat, 5, _ => true, -1, 400), Is.Zero);
			Assert.That(HarvFleeCA.CellCost(new CPos(9, 10), start, threat, 5, _ => false, -1, 400), Is.EqualTo(-1), "closer to the attacker");
			Assert.That(HarvFleeCA.CellCost(new CPos(11, 10), start, threat, 5, _ => false, -1, 400), Is.Zero);
			Assert.That(HarvFleeCA.CellCost(new CPos(11, 10), start, threat, 5, c => c != start, -1, 400), Is.EqualTo(-1), "never into an envelope");
			Assert.That(HarvFleeCA.CellCost(new CPos(11, 10), start, threat, 5, _ => true, -1, 400), Is.EqualTo(400), "already inside one: a way out");
		}

		[Test]
		public void WaypointsRunFromTheStartToTheGoal()
		{
			var path = Enumerable.Range(0, 10).Select(i => new CPos(i, 0)).ToArray();
			Assert.That(HarvFleeCA.Waypoints(path, 4), Is.EqualTo(new[] { path[4], path[8], path[9] }));
			Assert.That(HarvFleeCA.Waypoints(path.Take(1).ToArray(), 4), Is.EqualTo(new[] { path[0] }));
			Assert.That(HarvFleeCA.Waypoints(Array.Empty<CPos>(), 4), Is.Empty);
		}

		[Test]
		public void ALoneScoutStartsNoFlight()
		{
			Assert.That(HarvFleeCA.CountsAsRaid(1, 300, 1200, 50), Is.False);
			Assert.That(HarvFleeCA.CountsAsRaid(1, 700, 1200, 50), Is.True);
			Assert.That(HarvFleeCA.CountsAsRaid(2, 0, 1200, 50), Is.True);
			Assert.That(HarvFleeCA.CountsAsRaid(0, 900, 1200, 50), Is.False);
		}

		[Test]
		public void AnEnemyHeadingForAFieldCounts()
		{
			var sight = new HarvFleeSight();
			var field = new int2(1, 1);
			bool Look(int cells)
			{
				sight.StartLook();
				var heading = sight.Heading(field, 7, cells, 8);
				sight.EndLook();
				return heading;
			}

			Assert.That(Look(17), Is.False, "beyond the watch distance");
			Assert.That(Look(16), Is.False, "first seen");
			Assert.That(Look(15), Is.False);
			Assert.That(Look(14), Is.True, "closed the closing distance");
			Assert.That(Look(8), Is.True, "near the field");
			sight.StartLook();
			sight.EndLook();
			Assert.That(Look(14), Is.False, "out of sight, it is followed afresh");
		}

		[Test]
		public void TheRowIsOffByDefaultArmedInTheGenericBlockAndRegistered()
		{
			Assert.That(AblationIds.HarvHitFarGuard01, Is.EqualTo("harv_hit_far_guard_01"));
			Assert.That(new HarvesterBotModuleCAInfo().HarvHitFarGuard01, Is.False);
			var ai = Source("packaging/ai.yaml");
			Assert.That(ai.Split("HarvHitFarGuard01: true").Length - 1, Is.EqualTo(1));

			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(switches, Does.Contain("\n  harv_hit_far_guard_01: [harv_safe_01]"));
			Assert.That(switches, Does.Contain("\n  harv_hit_far_guard_01: capability  #"));
			Assert.That(switches, Does.Contain("\n    HarvesterBotModuleCA@generic:\n      HarvHitFarGuard01: true\n"));
		}

		[Test]
		public void TheFlightIsOneOrderSetPerCooldownOnTheSharedRouteWithNoNewLearnedKnob()
		{
			var glue = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.HarvSafe01.cs");
			Assert.That(glue, Does.Contain("if (HarvFlee(bot, self, dockClientManager, attacker, now))\n\t\t\t\treturn true;"), "after the cooldown and claim checks");
			Assert.That(glue.IndexOf("HarvSafeCA.RetreatDue(", StringComparison.Ordinal), Is.LessThan(glue.IndexOf("if (HarvFlee(", StringComparison.Ordinal)));

			var row = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.HarvHitFarGuard01.cs");
			Assert.That(row, Does.Contain("SafeRouteCA.For(player).Find("), "the shared safe route");
			Assert.That(row, Does.Contain("harvRetreatTick[self.ActorID] = now;"), "the retreat cooldown");
			Assert.That(row, Does.Not.Contain("RefineryLearn."), "no learned rank without the Orchestrator's word");
			Assert.That(row, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid HarvFleeRow("), "the log row is DEV only");
		}
	}
}
