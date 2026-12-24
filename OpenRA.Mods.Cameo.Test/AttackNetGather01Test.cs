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

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>ATTACK-NET-PUBLISH-01 part B2 with GUARD-FAR-ASSET-01: the own-base answer under the net-fight test, a core draft that gathers at the nearest own defence, no call for a garrisoned civilian house, a lost asset ends the guard.</summary>
	[TestFixture]
	public sealed class AttackNetGather01Test
	{
		const string Bots = "mods/CA/Traits/BotModules/";
		const int Budget = 250;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void ABuildingThatIsNotCoreIsAnsweredOnlyByAPoolThatCanWin()
		{
			// 1,860 of attackers at a building with 600 of defence: a pool of 500 would go in and die, a pool of 1,500 wins.
			Assert.That(AttackNetGatherCA.OwnHeld(false, 1860, 600, 500, AttackNetCA.Prior), Is.True);
			Assert.That(AttackNetGatherCA.OwnHeld(false, 1860, 600, 1500, AttackNetCA.Prior), Is.False);
			Assert.That(AttackNetGatherCA.OwnHeld(false, 1860, 600, 1500, 1600), Is.True, "a higher learned margin asks for more");
			Assert.That(AttackNetGatherCA.OwnHeld(true, 9000, 0, 500, AttackNetCA.Prior), Is.False, "a core building keeps the full draft");
			Assert.That(AttackNetGatherCA.OwnHeld(false, 0, 0, 500, AttackNetCA.Prior), Is.False, "no attacker seen: the blind draft is not touched");
		}

		[Test]
		public void TheGatherHasABudgetAndIsNotRepeatedAtOnce()
		{
			Assert.That(AttackNetGatherCA.MayStart(5000, -1, Budget), Is.True);
			Assert.That(AttackNetGatherCA.Open(5249, 5000, Budget), Is.True);
			Assert.That(AttackNetGatherCA.Open(5250, 5000, Budget), Is.False, "the budget is spent");
			Assert.That(AttackNetGatherCA.MayStart(5499, 5000, Budget), Is.False, "a guard is not pulled back again and again");
			Assert.That(AttackNetGatherCA.MayStart(5500, 5000, Budget), Is.True);
			Assert.That(AttackNetGatherCA.Open(5000, -1, Budget), Is.False);
		}

		[Test]
		public void TheGatherEndsWhenTheBuildingWouldFallFirst()
		{
			// The farthest unit is 10 cells (10,240) from the post at speed 64: 160 ticks.
			var eta = AttackNetGatherCA.Eta(10240, 64);
			Assert.That(eta, Is.EqualTo(160));
			Assert.That(AttackNetGatherCA.Eta(10240, 0), Is.EqualTo(0), "a unit without a speed is not waited for");

			// 1,000 of 1,500 health left after 50 ticks: 100 more ticks at that rate, less than twice 160.
			Assert.That(AttackNetGatherCA.FallsFirst(1500, 1000, 50, eta), Is.True);
			// 1,450 left after 50 ticks: 1,450 more ticks.
			Assert.That(AttackNetGatherCA.FallsFirst(1500, 1450, 50, eta), Is.False);
			Assert.That(AttackNetGatherCA.FallsFirst(1500, 1500, 50, eta), Is.False, "no damage seen yet");
			Assert.That(AttackNetGatherCA.FallsFirst(1500, 1600, 50, eta), Is.False, "repaired");
			Assert.That(AttackNetGatherCA.FallsFirst(1500, 0, 50, eta), Is.True);
		}

		[Test]
		public void AUnitInAFightIsNotPulledToThePost()
		{
			// Orchestrator 12-23: a unit with a target in range, or hit a moment ago, keeps fighting; only the ones on the way gather.
			Assert.That(AttackNetGatherCA.Fights(true, 5000, -1, 50), Is.True, "it aims at a target");
			Assert.That(AttackNetGatherCA.Fights(false, 5000, -1, 50), Is.False, "on the way: it gathers");
			Assert.That(AttackNetGatherCA.Fights(false, 5000, 4950, 50), Is.True, "hit 50 ticks ago");
			Assert.That(AttackNetGatherCA.Fights(false, 5000, 4949, 50), Is.False, "the hit is old");

			Assert.That(AttackNetGatherCA.HitTick(300, 260, 5000, -1), Is.EqualTo(5000), "health lost since the last pass");
			Assert.That(AttackNetGatherCA.HitTick(300, 300, 5000, 4900), Is.EqualTo(4900));
			Assert.That(AttackNetGatherCA.HitTick(0, 300, 5000, -1), Is.EqualTo(-1), "first pass: nothing to compare");
			Assert.That(AttackNetGatherCA.HitTick(260, 300, 5000, -1), Is.EqualTo(-1), "repaired or healed");

			// Three fighters at the building and no unit on the way: nobody is waited for, the gather ends.
			Assert.That(AttackNetGatherCA.Ends(true, true, true, false), Is.EqualTo("gathered"));
		}

		[Test]
		public void AUnitThatCannotMoveAndAReleasedGuardDoNotHoldTheGather()
		{
			// Astra F2: everyone has arrived except one member without a speed, and the building is losing health. It is no walker, so the gather ends.
			Assert.That(AttackNetGatherCA.Walks(false, false, 0), Is.False, "no speed: never arrives, not waited for");
			Assert.That(AttackNetGatherCA.Walks(false, true, 64), Is.False, "at the post");
			Assert.That(AttackNetGatherCA.Walks(true, false, 64), Is.False, "in a fight");
			Assert.That(AttackNetGatherCA.Walks(false, false, 64), Is.True);
			var outstanding = AttackNetGatherCA.Walks(false, true, 64) || AttackNetGatherCA.Walks(false, false, 0);
			Assert.That(AttackNetGatherCA.Ends(true, true, !outstanding, AttackNetGatherCA.FallsFirst(1500, 1400, 50, 0)), Is.EqualTo("gathered"));

			// Astra F3: a gather started at 5000 and its guard was released at 5100; the squad is filled again at 5200. The start tick is kept, so no new gather before 5500.
			Assert.That(AttackNetGatherCA.MayStart(5200, 5000, Budget), Is.False);
			Assert.That(AttackNetGatherCA.MayStart(5500, 5000, Budget), Is.True);
		}

		[Test]
		public void G4AndG5TheFarVillageHousesNoLongerDrainThePool()
		{
			// G4 t5,051-6,153: six pool units, then three one by one, for garrisoned houses at (66,35) and (55,28); the house was lost at t5,158 and stayed the
			// guard's asset until t6,153. G5 t5,833-6,954: nine units for houses at (49,23) and (53,16), guard value 6,890 -> 440.
			// A house is no yard, producer, refinery or harvester, so it never keeps the call; as a garrisoned civilian building it does not call at all (source pins below).
			Assert.That(AttackNetGatherCA.KeepsCall(false, false, false), Is.False, "a house, a power plant, a tech building");
			Assert.That(AttackNetGatherCA.KeepsCall(true, false, false), Is.True, "a yard or a producer");
			Assert.That(AttackNetGatherCA.KeepsCall(false, true, false), Is.True, "a refinery");
			Assert.That(AttackNetGatherCA.KeepsCall(false, false, true), Is.True, "a harvester");

			// Another building that is not one of those: G4's three single units (about 400 each) against the attack that had just beaten 2,560 stay home.
			Assert.That(AttackNetGatherCA.OwnHeld(AttackNetGatherCA.KeepsCall(false, false, false), 2560, 400, 400, AttackNetCA.Prior), Is.True, "never send what we have");
			Assert.That(AttackNetGatherCA.OwnHeld(AttackNetGatherCA.KeepsCall(false, true, false), 2560, 400, 400, AttackNetCA.Prior), Is.False, "a refinery keeps its call");

			// G4 t5,158: the house is lost. The guard ends at once instead of about 1,000 ticks later.
			Assert.That(AttackNetGatherCA.AssetLost(true, false, true, false), Is.True, "destroyed");
			Assert.That(AttackNetGatherCA.AssetLost(true, true, false, false), Is.True, "no longer ours: the garrison is gone and the house changed hands");
			Assert.That(AttackNetGatherCA.AssetLost(true, true, true, false), Is.False, "it stands and is ours");
			Assert.That(AttackNetGatherCA.AssetLost(false, false, false, false), Is.False, "a guard bound to a cell only");
			Assert.That(AttackNetGatherCA.AssetLost(true, false, true, true), Is.False, "a core building is under attack: the core rules decide");

			var glue = Source(Bots + "SquadManagerBotModuleCA.AttackNetGather.cs");
			Assert.That(glue, Does.Contain("bool AttackNetNoCall(Actor asset) => AttackNetOn && asset != null && IsGarrisonCivilian(asset.Info);"), "the existing civilian-garrison test (owner changes with the garrison); own bunkers and defences are not that");
			var manager = Source(Bots + "SquadManagerBotModuleCA.cs");
			var noCall = manager.IndexOf("if (AttackNetNoCall(self))\n\t\t\t\treturn;", StringComparison.Ordinal);
			Assert.That(noCall, Is.GreaterThan(manager.IndexOf("void RespondToAssetAttack(", StringComparison.Ordinal)));
			Assert.That(noCall, Is.LessThan(manager.IndexOf("if (FirePriorityAsset(self))", StringComparison.Ordinal)), "before the own-base answer and the team alarm");
			var guard = Source(Bots + "SquadManagerBotModuleCA.AttackNetGuard.cs");
			Assert.That(guard, Does.Contain("if (AttackNetNoCall(friendly))"), "nor the local-hit draft");
			var scan = Source(Bots + "SquadManagerBotModuleCA.DefendAlly.cs");
			var listed = scan.IndexOf("if (allyHp.TryGetValue(f.ActorID, out var last) && DefendAllyCA.Dropped(last, hp) && !AttackNetNoCall(f))\n\t\t\t\t\t\tdefendAllyAttacked.Add(f);", StringComparison.Ordinal);
			Assert.That(listed, Is.GreaterThanOrEqualTo(0), "Astra F1 (cf885616): a damaged house never enters the list, so it takes none of the three team-alarm slots and is no blind victim");
			Assert.That(listed, Is.LessThan(scan.IndexOf("TeamDefendScan(now);", StringComparison.Ordinal)), "a house hit first and a refinery hit after it: the refinery is the first entry the alarm reads");
			Assert.That(guard, Does.Contain("var core = CoreUnderAttackNow || (friendly.Owner == Player && AttackNetKeepsCall(friendly));"));
			var scope = Source(Bots + "SquadManagerBotModuleCA.GuardReleaseScope01.cs");
			var lost = scope.IndexOf("if (AttackNetAssetLost(guard))", StringComparison.Ordinal);
			Assert.That(lost, Is.GreaterThan(scope.IndexOf("internal bool ShouldReleaseScopedDefenders(", StringComparison.Ordinal)));
			Assert.That(lost, Is.LessThan(scope.IndexOf("if (now < releaseScopeNextCheck)", StringComparison.Ordinal)), "at once: before the check interval and every blocker");
		}

		[Test]
		public void AHitJustBeforeTheGatherStillMakesAFighter()
		{
			// Astra F2 (cf885616): a defender is hit at t5000, the core draft starts at t5001, at t5002 it reloads and does not aim. The health table is new,
			// so the comparison knows nothing (-1); the hit the attack callback recorded decides.
			var sampled = AttackNetGatherCA.HitTick(0, 300, 5001, -1);
			Assert.That(sampled, Is.EqualTo(-1));
			Assert.That(AttackNetGatherCA.Fights(false, 5001, AttackNetGatherCA.LastHit(sampled, 5000), 50), Is.True, "age 1");
			Assert.That(AttackNetGatherCA.Fights(false, 5050, AttackNetGatherCA.LastHit(sampled, 5000), 50), Is.True, "age 50");
			Assert.That(AttackNetGatherCA.Fights(false, 5051, AttackNetGatherCA.LastHit(sampled, 5000), 50), Is.False, "age 51: it walks");
			Assert.That(AttackNetGatherCA.Fights(false, 5001, AttackNetGatherCA.LastHit(sampled, -1), 50), Is.False, "a first look with no hit on record can still walk");
			Assert.That(AttackNetGatherCA.LastHit(5020, 5000), Is.EqualTo(5020), "the newer of the two");

			Assert.That(AttackNetGatherCA.HitKept(5050, 5000, 50), Is.True);
			Assert.That(AttackNetGatherCA.HitKept(5051, 5000, 50), Is.False, "pruned past the window");

			var glue = Source(Bots + "SquadManagerBotModuleCA.AttackNetGather.cs");
			Assert.That(glue, Does.Contain("attackNetHitTicks.TryGetValue(actor.ActorID, out var recorded) ? recorded : -1);"));
			Assert.That(glue, Does.Contain("|| e.Damage is not { Value: > 0 } || !FireEnemyHit(e) || FirePriorityAsset(self))"), "an enemy hit on a unit; a repair, own fire, a building or a harvester is not one");
			var start = glue.Substring(glue.IndexOf("void AttackNetGatherStart(", StringComparison.Ordinal), glue.IndexOf("void AttackNetNoteHit(", StringComparison.Ordinal) - glue.IndexOf("void AttackNetGatherStart(", StringComparison.Ordinal));
			Assert.That(start, Does.Not.Contain("attackNetHitTicks"), "the recorded hits survive the start of a gather");
			var manager = Source(Bots + "SquadManagerBotModuleCA.cs");
			Assert.That(manager, Does.Contain("NoteTerrainHurt(self, e);\n\t\t\tAttackNetNoteHit(self, e);"), "before the squad-fire filter");
		}

		[Test]
		public void TheGatherEndsInThisOrder()
		{
			Assert.That(AttackNetGatherCA.Ends(true, true, false, false), Is.Null, "it holds");
			Assert.That(AttackNetGatherCA.Ends(false, true, false, false), Is.EqualTo("budget"));
			Assert.That(AttackNetGatherCA.Ends(true, false, false, false), Is.EqualTo("victim_gone"));
			Assert.That(AttackNetGatherCA.Ends(true, true, true, false), Is.EqualTo("gathered"), "they go in together");
			Assert.That(AttackNetGatherCA.Ends(true, true, false, true), Is.EqualTo("falls_first"));
		}

		[Test]
		public void TheOwnBaseAnswerAndTheProtectionStateAsk()
		{
			var own = Source(Bots + "SquadManagerBotModuleCA.Pipeline02.cs");
			var need = own.IndexOf("need = DefendArbiterCA.Need(attack, defence, margin);", StringComparison.Ordinal);
			var net = own.IndexOf("need = AttackNetOwnNeed(victim, core, attack, defence, poolValue, need);", StringComparison.Ordinal);
			var pick = own.IndexOf("var outside = new List<UnitWposWrapper>();", StringComparison.Ordinal);
			Assert.That(need, Is.GreaterThanOrEqualTo(0));
			Assert.That(net, Is.GreaterThan(need), "after the need is known");
			Assert.That(pick, Is.GreaterThan(net), "before any unit is taken");
			Assert.That(own, Does.Contain("AttackNetGatherStart(core, victim, at, protectSq, fromPool + fromSquads);"));

			var state = Source(Bots + "Squads/States/ProtectionStatesCA.cs");
			var release = state.IndexOf("owner.SquadManager.ReleaseDefenders(owner.Bot, owner);", StringComparison.Ordinal);
			var gather = state.IndexOf("if (owner.SquadManager.AttackNetGatherHolds(owner, out var post, out var walkers))\n\t\t\t{\n\t\t\t\tQueueDeduped(owner, \"AttackMove\", SquadOrderKey.ForCell(\"AttackMove\", post), Target.FromCell(owner.World, post), walkers.ToArray());\n\t\t\t\treturn;\n\t\t\t}", StringComparison.Ordinal);
			var leash = state.IndexOf("if (owner.SquadManager.ProtectLeashApplies(owner)", StringComparison.Ordinal);
			Assert.That(gather, Is.GreaterThan(release), "a release comes first");
			Assert.That(leash, Is.GreaterThan(gather), "before the squad engages");

			var glue = Source(Bots + "SquadManagerBotModuleCA.AttackNetGather.cs");
			Assert.That(glue, Does.Contain("public readonly int AttackNetGatherMaxTicks = 250;"));
			Assert.That(glue, Does.Contain("if (!AttackNetOn || need <= 0)\n\t\t\t\treturn need;"), "the switch of part A");
			Assert.That(glue, Does.Contain("|| !(core || AttackNetKeepsCall(victim)) ||"), "only the draft for a yard, producer, refinery or harvester gathers");
			Assert.That(glue, Does.Contain("if (attackNetGatherOver || !AttackNetOn || !ReferenceEquals(guard, attackNetGatherGuard))\n\t\t\t\treturn false;"), "only the guard that was drafted");
			Assert.That(glue, Does.Contain("!a.Info.HasTraitInfo<BuildingInfo>()"), "the post is any own armed building, no type list");
			Assert.That(glue, Does.Contain("if (!AttackNetGatherCA.Walks(AttackNetGatherCA.Fights(aiming, now, hit, Info.ProtectInterval), gap.HorizontalLengthSquared <= near, speed))\n\t\t\t\t\tcontinue;\n\n\t\t\t\twalkers.Add(actor);"), "a fighter, a unit at the post and a unit that cannot move get no order and are not waited for");
			Assert.That(state.Substring(gather, 400), Does.Not.Contain("QueueRallyOrder("), "the gather order is its own attack-move: an old lure latch (mode 2 = Move) cannot turn it into a walk without fighting");
			Assert.That(glue, Does.Contain("if (guard != null && ReferenceEquals(guard, attackNetGatherGuard))\n\t\t\t\tAttackNetGatherEnd();"), "a released guard ends its gather");
			var end = glue.Substring(glue.IndexOf("void AttackNetGatherEnd()", StringComparison.Ordinal), 260);
			Assert.That(end, Does.Contain("attackNetGatherGuard = null;").And.Contain("attackNetGatherVictim = null;").And.Contain("attackNetGatherHealth = null;"));
			Assert.That(end, Does.Not.Contain("attackNetGatherStart"), "the start tick stays for the 500-tick spacing");
			var door = Source(Bots + "SquadManagerBotModuleCA.cs");
			Assert.That(door, Does.Contain("ClearGuardReleaseScope();\n\t\t\tAttackNetGatherRelease(protectSq);"), "the one release path");
			Assert.That(glue, Does.Contain("stands, walkers.Count == 0,"), "fighters are not waited for");
		}
	}
}
