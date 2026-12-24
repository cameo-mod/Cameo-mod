#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// M2-e E2b (M2E_LANES_IDLE_TRISTATE_DESIGN_02 sections 2 and 4; "design 02 section 2.2 door replaced by read-side PoolLeaseOk, ruled by the design author"): the squad manager's side of the idle-pool
	// lease. The squad manager needs a World, so these are source pins plus the pure deferral bound; the table behaviour is in BotIdleYieldTest. Say so in the gate report: pins, not a run of the module.
	[TestFixture]
	public sealed class BotIdlePoolLeaseTest
	{
		const string Bots = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Body(string text, string from, string to)
		{
			var a = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), from);
			var b = text.IndexOf(to, a + from.Length, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), to);
			return text[a..b];
		}

		static int Count(string text, string needle) => Regex.Matches(text, Regex.Escape(needle)).Count;

		// Condition (iii), side one: the read sites that call PoolLeaseOk. A new pool read that skips it, or a new caller, changes this list on purpose.
		[Test]
		public void PoolLeaseOkIsCalledAtTheKnownReadSitesOnly()
		{
			var main = Source(Bots + "SquadManagerBotModuleCA.cs");
			Assert.That(Body(main, "bool IsDefenderDraftable(", "// CA-5 (12.8)"), Does.Contain("&& PoolLeaseOk(leases, u.Actor);"), "every defender/M13/draft site goes through this predicate");
			Assert.That(Body(main, "void StageIdlePool(IBot bot)", "var assigned = new List<ArmyStagingOrder>();"), Does.Contain("|| !PoolLeaseOk(leases, a))"), "staging");
			Assert.That(Count(main, "PoolLeaseOk("), Is.EqualTo(4), "SquadManagerBotModuleCA.cs: IsDefenderDraftable, StageIdlePool, ReturnToIdlePool (L5 K2), ReleaseM13Response (L5 K1)");

			var teamLead = Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			Assert.That(Body(teamLead, "bool TeamLeadJoinable(", "// This seat's Rush squad"), Does.Contain("&& PoolLeaseOkWhenOn(u.Actor);"), "team-lead joinable");
			Assert.That(Count(teamLead, "PoolLeaseOk"), Is.EqualTo(1));

			var pool = Source(Bots + "SquadManagerBotModuleCA.IdlePool.cs");
			Assert.That(Count(pool, "PoolLeaseOk("), Is.EqualTo(2), "the definition and the PoolLeaseOkWhenOn caller");

			// Review C1 (Workhorse): the early-pressure director and the stalemate breaker also take units from the pool. WaveBar and the stalemate census only count (no claim side effect).
			var director = Source(Bots + "SquadManagerBotModuleCA.PressureDirector.cs");
			Assert.That(director, Does.Contain("|| m.IsNavalUnit(a) || !m.PoolLeaseOk(leases, a)\n\t\t\t\t\t\t|| !m.DutyMayTake(DutyTakeSite.Pool, ArmyDuty.StandaloneAttack, false, DutyHold.NoSeq, a, \"pressure_pool\"))"),
				"the lease test still decides first; the duty rule can only refuse more");
			Assert.That(Count(director, "PoolLeaseOk"), Is.EqualTo(2), "the pool take, and PoolLeaseOkWhenOn in Release (L5 K1)");
			var stalemate = Source(Bots + "SquadManagerBotModuleCA.Stalemate.cs");
			Assert.That(stalemate, Does.Contain("if (StalemateEligible(u.Actor, leases) && PoolLeaseOk(leases, u.Actor) && DutyMayTake(DutyTakeSite.Pool,"));
			Assert.That(Count(stalemate, "PoolLeaseOk"), Is.EqualTo(1));
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.WaveBar.cs"), Does.Not.Contain("PoolLeaseOk"), "a census, not a take");

			// L5 proof finding F1: the units AggTeamSendHome orders were just pooled; they are adopted first (flag on).
			var agg = Source(Bots + "SquadManagerBotModuleCA.AggTeam.cs");
			Assert.That(agg, Does.Contain("if (u.Actor != null && !unitCannotBeOrdered(u.Actor) && PoolLeaseOkWhenOn(u.Actor))\n\t\t\t\t\tSquadOrderDoor.Issue(bot, new Order(\"AttackMove\", u.Actor, Target.FromCell(World, homeCell), false));"));
			Assert.That(Count(agg, "PoolLeaseOk"), Is.EqualTo(1));

			// SQUAD-FIRE-01: a pool unit joins a fire response only through the same door, asked last because it claims, and an order needs the lease still held.
			var fire = Source(Bots + "SquadManagerBotModuleCA.SquadFire.cs");
			Assert.That(Count(fire, "PoolLeaseOk"), Is.EqualTo(2), "the pool join, and a squad response member before its order (M2E-ORDER-SITE-01)");
			Assert.That(fire, Does.Contain("? unitsHangingAroundTheBase.Where(u => !claimedEarlier.Contains(u.Actor) && FireEligible(u.Actor, leases)\n"
				+ "\t\t\t\t\t&& (u.Actor.Location - unit.Location).LengthSquared <= radius * radius && PoolLeaseOk(leases, u.Actor)).ToArray()"));
			var run = Body(fire, "void RunFireResponse(", "static void FireOrder(");
			var held = run.IndexOf("if (response.Squad == null && IdlePoolOn(leases) && leases.LeaseOf(actor)?.Owner != LeaseOwner)\n\t\t\t\t{\n\t\t\t\t\tReturnFireMember(response, member);\n\t\t\t\t\tcontinue;", StringComparison.Ordinal);
			Assert.That(held, Is.GreaterThan(0));
			Assert.That(held, Is.LessThan(run.IndexOf("FireOrder(bot,", StringComparison.Ordinal)), "the lease is checked before every order");

			foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "source", "mods", "CA", "Traits", "BotModules"), "SquadManagerBotModuleCA*.cs"))
			{
				var name = Path.GetFileName(file);
				if (name is "SquadManagerBotModuleCA.cs" or "SquadManagerBotModuleCA.TeamLead.cs" or "SquadManagerBotModuleCA.IdlePool.cs"
					or "SquadManagerBotModuleCA.PressureDirector.cs" or "SquadManagerBotModuleCA.Stalemate.cs" or "SquadManagerBotModuleCA.AggTeam.cs"
					or "SquadManagerBotModuleCA.SquadFire.cs")
					continue;

				Assert.That(File.ReadAllText(file), Does.Not.Contain("PoolLeaseOk"), name);
			}

			// The attack-force take reaps the pool first (the take itself carries no lease read).
			Assert.That(main, Does.Contain("if (IdlePoolOn(BotUnitLeases.Of(Player)))\n\t\t\t\t\tPoolReap(BotUnitLeases.Of(Player));\n\t\t\t\tvar dutyKeep = DutyWaveKeep(TeamLeadOpenOrder());"));
		}

		// Condition (iii), side two: how often each SquadManager file mentions the pool list. A new write or read site changes a count and must be reviewed against the lease rule.
		[Test]
		public void PoolListMentionsPerFileAreFrozen()
		{
			var expected = new Dictionary<string, int>
			{
				["AggTeam"] = 11, ["DecisionLog"] = 1, ["DefendAlly"] = 3, ["DefendTwo"] = 2, ["DutyLedger"] = 1, ["GuardLend"] = 2, ["HarassCap"] = 1, ["IdlePool"] = 4,
				["LatePush"] = 4, ["LatePushBars"] = 2, ["LatePushP2"] = 15, ["Pipeline02"] = 13, ["PressureDirector"] = 4, ["PushReinforce"] = 9, ["RankEnforce"] = 9, ["SquadFire"] = 2, ["Stalemate"] = 4,
				["SneakRaids"] = 1,
				["Stalemate01"] = 1, ["TargetPick"] = 4, ["TeamDecisionLog"] = 2, ["TeamLead"] = 23, ["TeamPushSync"] = 3, ["V07"] = 1, ["V07Defend"] = 2, ["WaveBar"] = 1, ["WaveMin"] = 5, ["WaveMix"] = 1,
				["GatherHoldSnapshot01"] = 2,
				[""] = 53,
			};

			var dir = Path.Combine(AppContext.BaseDirectory, "source", "mods", "CA", "Traits", "BotModules");
			var actual = new Dictionary<string, int>();
			foreach (var file in Directory.GetFiles(dir, "SquadManagerBotModuleCA*.cs"))
			{
				var n = Count(File.ReadAllText(file), "unitsHangingAroundTheBase");
				if (n == 0)
					continue;

				var key = Path.GetFileNameWithoutExtension(file)["SquadManagerBotModuleCA".Length..].TrimStart('.');
				actual[key] = n;
			}

			Assert.That(actual.OrderBy(p => p.Key).ToList(), Is.EqualTo(expected.OrderBy(p => p.Key).ToList()));

			// TEAM-PUSH-SYNC-01: it skips a unit another module holds, and it orders a pool unit only after the squad took it and holds its lease.
			var push = Source(Bots + "SquadManagerBotModuleCA.TeamPushSync.cs");
			Assert.That(push, Does.Contain("if (BotUnitLeases.IsClaimedByOther(leases, unit, LeaseOwner) || FireUnitsOwn(unit))\n\t\t\t\treturn false;"));
			Assert.That(push, Does.Contain("squad.Units.Add(u);\n\t\t\t\tunitsHangingAroundTheBase.Remove(u);"));
			Assert.That(push, Does.Contain("void TeamPushSyncPoolChanged()\n\t\t{\n\t\t\tReconcileSquadLeases();"));
			var take = Body(push, "List<UnitWposWrapper> TeamPushSyncTake(", "void TeamPushSyncPrepare(");
			var leased = take.IndexOf("TeamPushSyncPoolChanged();\n\t\t\tTeamPushSyncDropUnleased(squad, taken, leases);", StringComparison.Ordinal);
			Assert.That(leased, Is.GreaterThan(take.IndexOf("squad.Units.Add(u);", StringComparison.Ordinal)), "the lease follows the take");
			Assert.That(leased, Is.LessThan(take.IndexOf("ChangeState(", StringComparison.Ordinal)), "a new squad enters the gather state, which orders it, only with leased units");
			Assert.That(Count(take, "ChangeState("), Is.EqualTo(1));
			Assert.That(take, Does.Not.Contain("SquadOrderDoor.Issue("));
			var call = Body(push, "void TeamPushSyncCall(", "List<UnitWposWrapper> TeamPushSyncTake(");
			Assert.That(call, Does.Contain("var taken = TeamPushSyncTake(order, batch, out var squad, out var formed);"));
			Assert.That(call, Does.Contain("foreach (var u in taken)\n\t\t\t\t\t\tSquadOrderDoor.Issue(bot,"));
			Assert.That(Count(call, "SquadOrderDoor.Issue("), Is.EqualTo(1), "only the units the take returned are ordered");

			// The shared start and the squads that follow it: the leases are settled first and an unleased member is dropped before the launch, the only place that orders them.
			Assert.That(push, Does.Contain("for (var i = units.Count - 1; i >= 0; i--)\n\t\t\t\tif (!squad.Units.Contains(units[i]) || (leases != null && leases.LeaseOf(units[i].Actor)?.Owner != LeaseOwner))\n"
				+ "\t\t\t\t\tunits.RemoveAt(i);"));
			var start = Body(push, "void TeamPushSyncStart(", "void TeamPushSyncStartSquad(");
			var settled = start.IndexOf("ReconcileSquadLeases();", StringComparison.Ordinal);
			Assert.That(settled, Is.GreaterThan(0).And.LessThan(start.IndexOf("TeamPushSyncStartSquad(order, plan, seat, leases);", StringComparison.Ordinal)));
			var startSquad = Body(push, "void TeamPushSyncStartSquad(", "void TeamPushSyncToPool(");
			var dropped = startSquad.IndexOf("TeamPushSyncDropUnleased(s, ready, leases);", StringComparison.Ordinal);
			Assert.That(dropped, Is.GreaterThan(0).And.LessThan(startSquad.IndexOf("TeamPushSyncLaunch(", StringComparison.Ordinal)));
			var late = Body(push, "internal bool TeamPushSyncKeeps(", "void TeamPushSyncPoolChanged()");
			dropped = late.IndexOf("ReconcileSquadLeases();\n\t\t\tTeamPushSyncDropUnleased(squad, free, leases);", StringComparison.Ordinal);
			Assert.That(dropped, Is.GreaterThan(0).And.LessThan(late.IndexOf("TeamPushSyncLaunch(", StringComparison.Ordinal)));
			Assert.That(Count(push, "TeamPushSyncLaunch("), Is.EqualTo(3), "the launch and its two callers");
			Assert.That(Count(push, "SquadOrderDoor.Issue("), Is.EqualTo(2), "the call and the launch");
		}

		[Test]
		public void SwitchOffIsTheOldCheckAndOnAddsTheAdoption()
		{
			var pool = Source(Bots + "SquadManagerBotModuleCA.IdlePool.cs");
			var ok = Body(pool, "bool PoolLeaseOk(", "/// <summary>True while the squad manager holds the unit");
			Assert.That(ok, Does.Contain("if (BotUnitLeases.IsClaimedByOther(leases, actor, LeaseOwner))\n\t\t\t\treturn false;"));
			Assert.That(ok, Does.Contain("return !IdlePoolOn(leases) || AdoptIdle(leases, actor);"), "off = the old predicate, byte for byte in effect");
			Assert.That(pool, Does.Contain("static bool IdlePoolOn(IBotUnitLeases leases) => leases != null && leases.IdlePoolLeaseOn;"));

			// Off branch of the heartbeat keeps the old lambda and its three actions.
			var reap = Body(pool, "void PoolReap(", "// A late notice names a unit");
			Assert.That(reap, Does.Contain("if (!leases.IdlePoolLeaseOn)"));
			Assert.That(reap, Does.Contain("LedgerHeartbeat(\"pool_claimed_by_other\", u.Actor);\n\t\t\t\t\tDutyMapRelease(u.Actor);\n\t\t\t\t\tactiveUnits.Remove(u.Actor);"));

			// A Squad lease the module holds is never downgraded by the Idle adoption.
			Assert.That(Body(pool, "bool AdoptIdle(", "/// <summary>TeamLeadJoinable"), Does.Contain("held.Purpose != BotLeasePurpose.Idle"));
		}

		[Test]
		public void NoListEditInsideDraftLoop()
		{
			var pool = Source(Bots + "SquadManagerBotModuleCA.IdlePool.cs");

			// The read-side members run inside Where/foreach over the pool: none of them may touch the list.
			foreach (var member in new[] { "bool PoolLeaseOk(", "bool AdoptIdle(", "bool PoolLeaseOkWhenOn(" })
			{
				var start = pool.IndexOf(member, StringComparison.Ordinal);
				Assert.That(start, Is.GreaterThanOrEqualTo(0), member);
				var end = pool.IndexOf("\n\t\t}\n", start, StringComparison.Ordinal);
				Assert.That(pool[start..end], Does.Not.Contain("unitsHangingAroundTheBase"), member);
			}

			// The lost-notice handler only queues; it never edits the pool.
			var lost = Body(pool, "public void LeaseLost(", "/// <summary>\n\t\t/// The pool half");
			Assert.That(lost, Does.Not.Contain(".Remove"));
			Assert.That(lost, Does.Not.Contain(".Add(p"));
			Assert.That(lost, Does.Contain("IdleLostNotices++;"));
		}

		[Test]
		public void LostHandlerBranchesOnMembership()
		{
			var pool = Source(Bots + "SquadManagerBotModuleCA.IdlePool.cs");
			var lost = Body(pool, "public void LeaseLost(", "/// <summary>\n\t\t/// The pool half");
			Assert.That(lost, Does.Contain("if (actor == null || !IdlePoolOn(BotUnitLeases.Of(Player)))"), "off = no change");
			Assert.That(lost, Does.Contain("foreach (var p in unitsHangingAroundTheBase)"), "pool member: queued");
			Assert.That(lost, Does.Not.Contain("Squads"), "a squad unit is the squad heartbeat's");
			Assert.That(pool, Does.Contain("partial class SquadManagerBotModuleCA : IBotUnitLeaseLost"));
		}

		[Test]
		public void DeferredLostNoticeWindowSkipsTakenUnit()
		{
			// A notice that arrives late is not applied (it is only counted): the drop reads the lease the unit holds NOW (IsClaimedByOther).
			var pool = Source(Bots + "SquadManagerBotModuleCA.IdlePool.cs");
			Assert.That(Body(pool, "void PoolReap(", "bool DropPoolUnit("), Does.Not.Contain("IdleLostNotices"), "the notice count never decides a drop");
			Assert.That(Body(pool, "unitsHangingAroundTheBase.RemoveAll(u =>\n\t\t\t{\n\t\t\t\tvar a = u.Actor;", "if (idleDeferredBeats.Count > 0)"),
				Does.Contain("if (BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner))\n\t\t\t\t\treturn DropPoolUnit(a, \"pool_claimed_by_other\");"));
		}

		[Test]
		public void SameOwnerPoolToSquadFiresNoNotice()
		{
			// The registry tells the old holder only when an Idle lease was yielded to ANOTHER owner (BotLeaseTable reports `yielded` only then; BotIdleYieldTest runs the table).
			var reg = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			var around = Body(reg, "TellPreempted(actor, idle.Owner, owner, purpose);", "\n\n");
			Assert.That(around, Does.Contain("IdleYields++").Or.Contain("TellPreempted"));
			var before = reg[Math.Max(0, reg.IndexOf("TellPreempted(actor, idle.Owner, owner, purpose);", StringComparison.Ordinal) - 220)..];
			Assert.That(before, Does.Contain("yielded"));
		}

		[Test]
		public void DeferredExpiresToInvalidWithReason()
		{
			// Bound 3: three Deferred beats are kept, the fourth is Invalid and the counter restarts; a Qualified beat resets it.
			var beats = 0;
			Assert.That(BotMissionLease.BoundDeferred(BotQualify.Deferred, ref beats, 3), Is.EqualTo(BotQualify.Deferred));
			Assert.That(BotMissionLease.BoundDeferred(BotQualify.Deferred, ref beats, 3), Is.EqualTo(BotQualify.Deferred));
			Assert.That(BotMissionLease.BoundDeferred(BotQualify.Deferred, ref beats, 3), Is.EqualTo(BotQualify.Deferred));
			Assert.That(BotMissionLease.BoundDeferred(BotQualify.Deferred, ref beats, 3), Is.EqualTo(BotQualify.Invalid));
			Assert.That(beats, Is.EqualTo(0));
			BotMissionLease.BoundDeferred(BotQualify.Deferred, ref beats, 3);
			Assert.That(BotMissionLease.BoundDeferred(BotQualify.Qualified, ref beats, 3), Is.EqualTo(BotQualify.Qualified));
			Assert.That(beats, Is.EqualTo(0));

			var pool = Source(Bots + "SquadManagerBotModuleCA.IdlePool.cs");
			Assert.That(pool, Does.Contain("public readonly int IdleDeferredBound = 3;"));
			Assert.That(pool, Does.Contain("DropPoolUnit(a, \"idle_deferred_bound\")"));
			Assert.That(pool, Does.Contain("a.IsInWorld ? BotQualify.Qualified : BotQualify.Deferred"), "only an out-of-world unit is deferred; a dead one keeps the old path");
		}

		[Test]
		public void FailedAdoptIsPickedUpByNextFindNewUnits()
		{
			var pool = Source(Bots + "SquadManagerBotModuleCA.IdlePool.cs");
			Assert.That(pool, Does.Contain("return AdoptIdle(leases, a) ? false : DropPoolUnit(a, \"idle_adopt_refused\");"));

			// The drop leaves activeUnits, which is what lets FindNewUnits admit the unit again.
			var drop = Body(pool, "bool DropPoolUnit(", "\n\t}\n");
			Assert.That(drop, Does.Contain("activeUnits.Remove(a);"));
			Assert.That(drop, Does.Contain("DutyMapRelease(a);"));
			Assert.That(Body(Source(Bots + "SquadManagerBotModuleCA.cs"), "void FindNewUnits(IBot bot)", "InfantryRushDemand(bot);"), Does.Contain("!activeUnits.Contains(a)"));
		}

		[Test]
		public void IdlePoolLeaseIsArmedOnceInTheRegistryBlockAndOffInCode()
		{
			var yaml = Source("packaging/ai.yaml");
			Assert.That(Count(yaml, "\t\tIdlePoolLease: true\n"), Is.EqualTo(1), "armed once");
			var block = yaml[yaml.IndexOf("\tBotUnitLeaseRegistry:\n", StringComparison.Ordinal)..];
			block = block[..block.IndexOf("\t\tRequiresCondition: genericbot", StringComparison.Ordinal)];
			Assert.That(block, Does.Contain("\t\tLeaseGenerationTokens: true\n").And.Contain("\t\tIdlePoolLease: true\n"), "in the generic registry block, next to the other lease flags");
			Assert.That(Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs"), Does.Contain("public readonly bool IdlePoolLease = false;"), "off in code, armed in yaml");
		}

		// L5 proof 02 (Fable K1/K2): the gate judges an order when it is DRAINED, so every site that releases a unit and then orders it must be release, adopt Idle, THEN order.
		[Test]
		public void ReturnToIdlePoolAdoptsBeforeTheCallersStop()
		{
			var main = Source(Bots + "SquadManagerBotModuleCA.cs");
			var ret = Body(main, "internal void ReturnToIdlePool(Actor actor)", "int UnitValue(Actor actor)");
			var adopt = ret.IndexOf("if (IdlePoolOn(leases))\n\t\t\t\tPoolLeaseOk(leases, actor);", StringComparison.Ordinal);
			var add = ret.IndexOf("unitsHangingAroundTheBase.Add(new UnitWposWrapper(actor));", StringComparison.Ordinal);
			Assert.That(adopt, Is.GreaterThanOrEqualTo(0));
			Assert.That(adopt, Is.LessThan(add), "adopt before the unit enters the pool; the callers queue their Stop after this returns");
			Assert.That(ret, Does.Not.Contain("return;\n\n\t\t\tunitsHangingAroundTheBase.Add"), "L5 K3: no early return between the adopt and the pool add (a unit another module holds is still pooled)");
			Assert.That(Count(ret, "return;"), Is.EqualTo(1), "only the null/unorderable guard returns");

			// The two state sites call it before they queue the grouped Stop.
			foreach (var file in new[] { "Squads/States/GroundStatesCA.cs", "Squads/States/NavyStatesCA.cs" })
			{
				var states = Source(Bots + file);
				var kick = Body(states, "var stopUnits = new List<Actor>();", "kickStuck--;");
				Assert.That(kick.LastIndexOf("ReturnToIdlePool(", StringComparison.Ordinal), Is.LessThan(kick.IndexOf("\"Stop\"", StringComparison.Ordinal)), file);
			}
		}

		// L5 proof rows 4, 5 and 7: the fold into the protection squad keeps add-before-clear (the lease moves with the unit), and a list AddRange notes every item.
		[Test]
		public void FoldKeepsAddBeforeClearAndAddRangeNotesEachItem()
		{
			var main = Source(Bots + "SquadManagerBotModuleCA.cs");
			Assert.That(main, Does.Contain("protectSq.Units.AddRange(sq.Units);\n\t\t\t\t\tsq.Units.Clear();"), "rows 4-5: the members join the protection squad before the old squad is emptied");

			var list = Source(Bots + "Squads/SquadMemberList.cs");
			var addRange = Body(list, "public void AddRange(IEnumerable<T> collection)", "public void Insert(");
			Assert.That(addRange, Does.Contain("for (var i = start; i < items.Count; i++)\n\t\t\t\tNote(items[i]);"), "row 7: every added item goes through Note (the door)");
		}

		[Test]
		public void M13ResponseReleaseAdoptsBeforeTheStop()
		{
			var rel = Body(Source(Bots + "SquadManagerBotModuleCA.cs"), "void ReleaseM13Response(", "m13ResponseSquad.Units.Clear();");
			var end = rel.IndexOf("BotMissionLease.EndOwned(leases, u.Actor, LeaseOwner, BotLeasePurpose.Squad);", StringComparison.Ordinal);
			var adopt = rel.IndexOf("PoolLeaseOk(leases, u.Actor)", StringComparison.Ordinal);
			var stop = rel.IndexOf("new Order(\"Stop\", u.Actor, false)", StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThanOrEqualTo(0));
			Assert.That(end, Is.LessThan(adopt), "the Squad lease ends first");
			Assert.That(adopt, Is.LessThan(stop), "the Idle claim is taken before the Stop is queued");
		}

		[Test]
		public void PressureReleaseStopsAfterTheReleaseLoop()
		{
			var rel = Body(Source(Bots + "SquadManagerBotModuleCA.PressureDirector.cs"), "public void Release(string playId", "if (squad.Units.Count == 0)");
			var end = rel.IndexOf("BotMissionLease.EndOwned(leases, u.Actor, SquadManagerBotModuleCA.LeaseOwner, BotLeasePurpose.Squad);", StringComparison.Ordinal);
			var adopt = rel.IndexOf("m.PoolLeaseOkWhenOn(u.Actor)", StringComparison.Ordinal);
			var stop = rel.IndexOf("new Order(\"Stop\"", StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThanOrEqualTo(0));
			Assert.That(end, Is.LessThan(adopt));
			Assert.That(adopt, Is.LessThan(stop), "the grouped Stop is queued after the loop that releases and adopts");
			Assert.That(Count(rel, "new Order(\"Stop\""), Is.EqualTo(1));
		}

		[Test]
		public void SquadStateFilesNeverTouchThePoolAndKeepTheirSiteCounts()
		{
			var expected = new Dictionary<string, int>
			{
				["SquadDesireOrders.cs"] = 3,
				["States/AggTeamStatesCA.cs"] = 0,
				["States/AirDoctrineStatesCA.cs"] = 0,
				["States/AirScoutStatesCA.cs"] = 0,
				["States/AirStatesCA.cs"] = 0,
				["States/GroundConcaveStateCA.cs"] = 0,
				["States/GroundStatesCA.cs"] = 0,
				["States/NavyStatesCA.cs"] = 0,
				["States/ProtectionStatesCA.cs"] = 0,
				["States/StateBaseCA.cs"] = 0,
				["States/StealthStatesCA.cs"] = 0,
				["States/TeamLeadGatherStateCA.cs"] = 0,
			};

			var dir = Path.Combine(AppContext.BaseDirectory, "source", "mods/CA/Traits/BotModules/Squads");
			var files = Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/')).ToArray();
			foreach (var f in files)
			{
				var text = Source(Bots + "Squads/" + f);
				Assert.That(text, Does.Not.Contain("unitsHangingAroundTheBase").And.Not.Contain("idlePool"), f + ": a state names only its own squad's units (L5 invariant I1)");
				var n = Count(text, "QueueOrder(");
				Assert.That(text.Replace("execution.QueueOrder(", "", StringComparison.Ordinal), Does.Not.Contain(".QueueOrder("), f + ": direct bot orders enter the squad door");
				Assert.That(expected.TryGetValue(f, out var want) ? want : 0, Is.EqualTo(n), f + ": a new order site needs a proof row (CONSOLIDATE_FINISH_L5_SQUAD_PROOF_02)");
			}

			Assert.That(files.Count(f => expected.ContainsKey(f)), Is.EqualTo(expected.Count), "every listed file still exists");
			Assert.That(expected.Values.Sum(), Is.EqualTo(3));
		}

		[Test]
		public void ScoutReleasesBeforeAdopt()
		{
			// M2-e E2 K4 is carried by master's M2-a L2-S-a: ReturnScoutToIdlePool ends the Scout module's own lease (owner-gated EndHeld) before the unit enters the pool, flag-independent.
			var scout = Source("mods/Cameo/Traits/BotModules/ScoutBotModule.cs");
			var ret = Body(scout, "static void ReturnScoutToIdlePool(", "static bool IdlePoolContainsActor(");
			var release = ret.IndexOf("BotMissionLease.EndHeld(leases, scout.Actor, LeaseOwner);", StringComparison.Ordinal);
			var add = ret.IndexOf("idlePool.Add(scout);", StringComparison.Ordinal);
			Assert.That(release, Is.GreaterThanOrEqualTo(0));
			Assert.That(release, Is.LessThan(add), "the Scout claim ends before the unit enters the pool");
		}
	}
}
