#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// AIR-TACTICAL-JUMP-01 (ROLES item 2, Orchestrator rulings): with the tactical_jump switch on, a far strike target is reached by a group
	// chrono jump: every member whose chrono is ready jumps to the same landing in the same tick; nobody jumps below the learned share of the
	// squad's value (rank 376); the landing must be threat-free and near-safe; the jumped group must pass the engage line (rank 375 is the
	// far-target distance). Row off = no jump.
	[TestFixture]
	public sealed class AirTacticalJump01Test
	{
		const string States = "mods/CA/Traits/BotModules/Squads/States/AirStatesCA.cs";
		const string Part = "mods/CA/Traits/BotModules/SquadManagerBotModuleCA.TacticalJump.cs";
		const string InfoPart = "mods/CA/Traits/BotModules/SquadManagerBotModuleCAInfo.TacticalJump.cs";
		const string Ablation = "mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.TacticalJump.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static int Count(string text, string needle) => text.Split(needle).Length - 1;

		static string TryJumpBody()
		{
			var doc = Source(States);
			var start = doc.IndexOf("HashSet<Actor> TryJump(SquadCA owner, Actor target, out CPos? leaderLanding)", StringComparison.Ordinal);
			var end = doc.IndexOf("public void Activate(SquadCA owner)", start, StringComparison.Ordinal);

			Assert.That(start, Is.GreaterThan(0));
			Assert.That(end, Is.GreaterThan(start));
			return doc.Substring(start, end - start);
		}

		[Test]
		public void TheJumpIsHookedBeforeTheStrikeRouteAndOnlyWhenTheSwitchIsOn()
		{
			var doc = Source(States);

			Assert.That(doc, Does.Contain("var jumped = needRoute && !rerouteAfterJump && owner.SquadManager.TacticalJumpOn ? TryJump(owner, owner.TargetActor, out leaderLanding) : null;"), "the jump is tried on a fresh route need, behind the switch");
			Assert.That(doc, Does.Contain("var needRoute = newTarget || routeOutcome == RouteOutcome.NotRouted;"));
		}

		[Test]
		public void EveryReadyMemberJumpsToOneLanding()
		{
			var body = TryJumpBody();

			Assert.That(body, Does.Contain("var jumpers = members"), "the jumpers are the members whose chrono can teleport");
			Assert.That(body, Does.Contain(".Where(j => j.Chrono != null && j.Chrono.CanTeleport)"), "readiness is the chrono CanTeleport");
			Assert.That(body, Does.Contain("if (jumpers.Count == 0)"), "no jump without a ready chrono");
			Assert.That(body, Does.Contain("foreach (var j in jumpers)"), "every ready member gets the same landing");
			Assert.That(body, Does.Contain("new Order(\"PortableChronoTeleport\", j.Actor, Target.FromCell(owner.World, landing), false)"), "the teleport order at the shared landing");
		}

		[Test]
		public void TheShareGateUsesLearnedValueAndNobodyJumpsBelowIt()
		{
			var body = TryJumpBody();

			Assert.That(body, Does.Contain("total += owner.SquadManager.JumpUnitValue(a)"), "the squad value is the unit value sum");
			Assert.That(body, Does.Contain("ready += owner.SquadManager.JumpUnitValue(j.Actor)"), "the ready value is the jumpers' value sum");
			Assert.That(body, Does.Contain("ready * 1000L < total * owner.SquadManager.TacticalJumpSharePermille"), "below the learned share (rank 376), nobody jumps");
		}

		[Test]
		public void TheLandingAndEngageGatesAreChecked()
		{
			var body = TryJumpBody();

			Assert.That(body, Does.Contain("if (distance < owner.SquadManager.TacticalJumpDistanceCells)"), "the far-target gate, learned distance (rank 375)");
			Assert.That(body, Does.Contain("var step = jumpers.Min(j => j.Chrono.MaxDistance);"), "the landing is at the shortest jumper's range");
			Assert.That(body, Does.Contain("if (!map.Contains(landing) || owner.SquadManager.JumpLandingThreatAt(landing) != 0"), "the landing is on the map and threat-free");
			Assert.That(body, Does.Contain("|| !NearToPosSafely(owner, map.CenterOfCell(landing)))"), "the landing is near-safe");
			Assert.That(body, Does.Contain("var line = owner.SquadManager.JumpEngageLinePermille();"), "the engage line (army.engage_line_permille)");
			Assert.That(body, Does.Contain("if (line <= 0)"), "the engage line fails closed at 0");
			Assert.That(body, Does.Contain("if (!EngageQuote.Engage(reach, enemy, line))"), "the jumped group passes the engage line against the enemy observed at the target");
			Assert.That(body, Does.Contain("var enemy = owner.SquadManager.JumpObservedEnemyAt(target.CenterPosition);"), "the observed enemy at the target, fog-honest");
		}

		[Test]
		public void TheRowIsOffByDefaultAndTheKnobsKeepTheirRanks()
		{
			var info = Source(InfoPart);
			var part = Source(Part);
			var ids = Source(Ablation);

			Assert.That(info, Does.Contain("public readonly bool TacticalJumpOn = false;"), "off by default until armed in ai.yaml");
			Assert.That(info, Does.Contain("public readonly int TacticalJumpDistanceCells = 24;"), "prior 24 cells");
			Assert.That(info, Does.Contain("public readonly int TacticalJumpSharePermille = 800;"), "prior 800 permille");
			Assert.That(part, Does.Contain("public const string TacticalJumpDistanceKnob = \"air.tactical_jump_distance_cells\";"), "rank 375 key");
			Assert.That(part, Does.Contain("public const string TacticalJumpShareKnob = \"air.tactical_jump_share_permille\";"), "rank 376 key");
			Assert.That(part, Does.Contain("ResolveTacticalJumpKnob(TacticalJumpDistanceKnob, Info.TacticalJumpDistanceCells, 4, 60)"));
			Assert.That(part, Does.Contain("internal bool TacticalJumpOn => Info.TacticalJumpOn && !ablateTacticalJump.Off(Player, AblationIds.TacticalJump);"));
			Assert.That(ids, Does.Contain("public const string TacticalJump = \"tactical_jump\";"));
		}

		[Test]
		public void TheSwitchIsArmedInEverySixGenericBlock()
		{
			var ai = Fixture("mcv_deploy_ai.yaml");

			Assert.That(Count(ai, "TacticalJumpOn: true"), Is.EqualTo(6), "the tactical_jump row arms the six generic personality blocks");
		}

		[Test]
		public void JumpOwesTheRouteAndHoldsTheTeleport()
		{
			var doc = Source(States);

			// A jump does not count as routed: the route is owed again once the hold has run out.
			Assert.That(doc, Does.Contain("const int JumpHoldTicks = 25;"), "the order debounce, a perf budget");
			Assert.That(doc, Does.Contain("if (owner.World.WorldTick < jumpUntilTick)"), "no route or attack order while the teleport is in flight");
			Assert.That(doc, Does.Contain("jumpUntilTick = owner.World.WorldTick + JumpHoldTicks;"), "the hold starts on the jump tick");
			Assert.That(doc, Does.Contain("if (jumped != null)\n\t\t\t\trouteOutcome = RouteOutcome.NotRouted;"), "a jump leaves the route owed");
		}

		[Test]
		public void JumpRoutingUsesTheLandingOnlyWhenTheLeaderJumps()
		{
			var doc = Source(States);
			var body = TryJumpBody();

			Assert.That(body, Does.Contain("leaderLanding = null;"));
			Assert.That(body, Does.Contain("if (jumped.Contains(leader))\n\t\t\t\tleaderLanding = landing;"));
			Assert.That(doc, Does.Contain("from: leaderLanding"));
		}

		[Test]
		public void TargetIsRevalidatedBeforeRoutingWhenTheHoldEnds()
		{
			var doc = Source(States);
			var hold = doc.IndexOf("if (owner.World.WorldTick < jumpUntilTick)", StringComparison.Ordinal);
			var targetCheck = doc.IndexOf("if (!owner.IsTargetValid || (rerouteAfterJump && !owner.IsTargetVisible))", StringComparison.Ordinal);
			var route = doc.IndexOf("var strikeRoute =", StringComparison.Ordinal);

			Assert.That(hold, Is.GreaterThanOrEqualTo(0));
			Assert.That(targetCheck, Is.GreaterThan(hold));
			Assert.That(route, Is.GreaterThan(targetCheck));
		}

		[Test]
		public void TheJumpersAreSkippedInTheMoveLoopAndTheJumpReturnsThemAll()
		{
			var doc = Source(States);
			var body = TryJumpBody();

			Assert.That(doc, Does.Contain("if (jumped != null && jumped.Contains(a.Actor))"), "the jumpers' teleport orders stand");
			Assert.That(body, Does.Contain("jumped.Add(j.Actor);").And.Contain("return jumped;"), "the jumpers come back to the caller");
			Assert.That(body, Does.Not.Contain("return true;"), "the old bool return is gone");
		}
	}
}
