#region Copyright & License Information
/* Copyright OpenRA Developers and Contributors. See COPYING. */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>TIB-STEP-OFF-01: an idle unit that the ground hurts moves once to the nearest cell that does not, never toward the enemy.</summary>
	[TestFixture]
	public sealed class TerrainStepOff01Test
	{
		const string Bots = "mods/CA/Traits/BotModules/";
		static readonly CPos From = new(50, 50);

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string part) => Regex.Matches(text, Regex.Escape(part)).Count;

		// A field of Tiberium: every cell within the radius of its centre (squares, as walking steps count).
		static bool Field(CPos cell, CPos centre, int radius) => Math.Max(Math.Abs(cell.X - centre.X), Math.Abs(cell.Y - centre.Y)) <= radius;

		static CPos? Step(int radius, IReadOnlyList<CPos> enemies, Func<CPos, CPos, bool> canStep = null)
		{
			var nearest = TerrainStepOffCA.NearestSquared(From, enemies);
			return TerrainStepOffCA.FirstCell(From, TerrainStepOffCA.Steps,
				(a, b) => (canStep == null || canStep(a, b)) && TerrainStepOffCA.NearestSquared(b, enemies) >= nearest,
				c => !Field(c, From, radius));
		}

		[Test]
		public void OnlyAUnitThatLosesHealthIsHurt()
		{
			Assert.That(TerrainStepOffCA.StillHurt(1000, 800), Is.True);
			Assert.That(TerrainStepOffCA.StillHurt(1000, 1000), Is.False, "it heals as fast as it is hurt");
			Assert.That(TerrainStepOffCA.StillHurt(1000, 1200), Is.False, "it heals there");
			Assert.That(TerrainStepOffCA.StillHurt(1000, 0), Is.False, "dead");
		}

		[Test]
		public void TheNearestCellOffTheFieldIsTaken()
		{
			var cell = Step(2, []);
			Assert.That(cell.HasValue, Is.True);
			Assert.That(Field(cell.Value, From, 3), Is.True, "three walking steps, not more");
			Assert.That(Field(cell.Value, From, 2), Is.False);
		}

		[Test]
		public void AFieldWiderThanTheSearchGivesNoCell()
		{
			Assert.That(Step(TerrainStepOffCA.Steps, []), Is.Null);
			Assert.That(Step(TerrainStepOffCA.Steps - 1, []), Is.Not.Null);
		}

		[Test]
		public void NeverTowardTheNearestEnemy()
		{
			var enemies = new List<CPos> { new(56, 50) };
			var cell = Step(2, enemies);
			Assert.That(cell.HasValue, Is.True);
			Assert.That(TerrainStepOffCA.NearestSquared(cell.Value, enemies), Is.GreaterThanOrEqualTo(TerrainStepOffCA.NearestSquared(From, enemies)));

			// Only the side of the enemy is open: the unit stays.
			Assert.That(Step(2, enemies, (_, b) => b.X >= 51), Is.Null);
		}

		[Test]
		public void AGuardStepsInsideItsRadiusOrStays()
		{
			// The post is 4 cells west of the unit; the field reaches 2 cells around the unit.
			var post = new CPos(46, 50);
			CPos? Guard(int radius) => TerrainStepOffCA.FirstCell(From, TerrainStepOffCA.Steps, (_, _) => true,
				c => (c - post).LengthSquared <= radius * radius && !Field(c, From, 2));

			var cell = Guard(5);
			Assert.That(cell.HasValue, Is.True);
			Assert.That((cell.Value - post).LengthSquared, Is.LessThanOrEqualTo(25));
			Assert.That(Field(cell.Value, From, 2), Is.False);

			// Every cell of a circle this small around a post in the middle of the field hurts: the guard stays.
			Assert.That(TerrainStepOffCA.FirstCell(From, TerrainStepOffCA.Steps, (_, _) => true, c => (c - From).LengthSquared <= 4 && !Field(c, From, 2)), Is.Null);
		}

		[Test]
		public void TheStepGoesAroundAWallNotThroughIt()
		{
			// A wall on x = 49 from y = 40 to 60; east of the unit nothing can be stepped on.
			var cell = Step(1, [], (_, b) => b.X <= 50 && b.X != 49);
			Assert.That(cell, Is.EqualTo(new CPos(50, 48)).Or.EqualTo(new CPos(50, 52)));
			Assert.That(Step(1, [], (_, _) => false), Is.Null, "walled in");
		}

		[Test]
		public void NoEnemyIsNoLimit()
		{
			Assert.That(TerrainStepOffCA.NearestSquared(From, []), Is.EqualTo(int.MaxValue));
			Assert.That(TerrainStepOffCA.NearestSquared(From, [new CPos(53, 54), new CPos(50, 48)]), Is.EqualTo(4));
		}

		[Test]
		public void TheSearchIsBounded()
		{
			var visited = 0;
			Assert.That(TerrainStepOffCA.FirstCell(From, TerrainStepOffCA.Steps, (_, _) => true, _ =>
			{
				visited++;
				return false;
			}), Is.Null);
			Assert.That(visited, Is.EqualTo(17 * 17 - 1), "each cell once");
		}

		[Test]
		public void TheWiring()
		{
			var part = Source(Bots + "SquadManagerBotModuleCA.TerrainStepOff.cs");
			Assert.That(part, Does.Contain("if (hit.Attacker != World.WorldActor || hit.Damage is not { Value: > 0 } || unit.Owner != Player)"), "terrain damage that was really taken");
			Assert.That(part, Does.Contain("unit.TraitsImplementing<DamagedByTerrain>().Where(t => !t.IsTraitDisabled && t.Info.Damage > 0)"), "the unit's own traits, no type list");
			Assert.That(part, Does.Not.Contain("\"Tiberium\"").And.Not.Contain("Info.Name =="), "no terrain name, no unit name");
			Assert.That(part, Does.Contain("if (leases?.LeaseOf(unit) is { Purpose: BotLeasePurpose.Repair })"), "a unit waiting for repair stays");
			Assert.That(part, Does.Contain("if (!FireEligible(unit, leases))"), "fire response and other modules keep the unit");
			Assert.That(part, Does.Contain("return !(squad.IsTargetValid && squad.IsTargetVisible) && !fireUnits.ContainsKey(unit) && !BotUnitLeases.IsClaimedByOther(leases, unit, LeaseOwner);"), "a guard only while it has nothing to fight");
			Assert.That(part.IndexOf("if (OnGuard(squad))", StringComparison.Ordinal), Is.LessThan(part.IndexOf("if (!FireEligible(unit, leases))", StringComparison.Ordinal)), "the guard duty itself does not refuse the step");
			Assert.That(part, Does.Contain("return FireMayInterrupt(squad);"), "an idle or gathering squad only");
			Assert.That(part, Does.Contain("c => inArea(c) && !TerrainHurts(hurting, c)"), "the end cell lies in the unit's own area");
			Assert.That(part, Does.Contain("return c => (c - rally).LengthSquared <= reach;"), "a gathering unit stays where it counts as arrived");
			Assert.That(part, Does.Contain("return c => (leash >= 0 ? !ProtectBeyond(squad, c, leash) : (c - leader).LengthSquared <= Info.ProtectionScanRadius * Info.ProtectionScanRadius)"), "a guard stays inside its leash");
			Assert.That(part, Does.Contain("&& (!holds || (c - post).LengthSquared <= Info.LureRallyRadiusCells * Info.LureRallyRadiusCells);"), "and at the rally point it holds");
			Assert.That(part, Does.Contain("WDist.FromCells(TerrainStepOffCA.EnemyCells + TerrainStepOffCA.Steps)"), "enemies near the far end of the search count too");
			Assert.That(Count(part, "SquadOrderDoor.Issue("), Is.EqualTo(1), "one Move through the one door");
			Assert.That(part, Does.Contain("SquadOrderDoor.Issue(bot, new Order(\"Move\", unit, Target.FromCell(World, cell.Value), false));"));
			Assert.That(part, Does.Not.Contain("dutyMap[").And.Not.Contain("TryClaim"), "no duty and no lease is written");

			var manager = Source(Bots + "SquadManagerBotModuleCA.cs");
			Assert.That(Count(manager, "TerrainStepOffTick(bot);"), Is.EqualTo(1));
			Assert.That(Count(manager, "NoteTerrainHurt(self, e);"), Is.EqualTo(1));

			Assert.That(AblationIds.TerrainStepOff01, Is.EqualTo("terrain_step_off_01"));
			Assert.That(new SquadManagerBotModuleCAInfo().TerrainStepOff, Is.False, "code default off");

			var ai = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(ai, @"\n\t\tTerrainStepOff: true\n").Count, Is.EqualTo(6), "the six generic personalities");
			var classic = ai.IndexOf("\tSquadManagerBotModuleCA@classic:", StringComparison.Ordinal);
			Assert.That(classic, Is.GreaterThan(ai.LastIndexOf("\t\tTerrainStepOff: true", StringComparison.Ordinal)), "classic stays as it is");
		}
	}
}
