#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software.
 * It is made available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// OBSERVATION-GAP P0 D2(e) look-unit (row scout_look_unit; DELTA_01 C3, DELTA_02 K2, DELTA_03 0cb456df N1 option (b); Fable review 0cb456df note N1).
	// The squad manager and the scout module need a world, so the lease sequence runs on a fake service over the production lease table (BotLeaseTable) with a
	// model of the squad manager's three pool steps (sweep, draft, FindNewUnits) that uses the very predicate the real steps use (IsClaimedByOther), and the real
	// steps and their order are pinned in the source.
	[TestFixture]
	public sealed class ObservationGapLookUnitTest
	{
		const string ScoutOwner = "ScoutBotModule";
		const string SquadOwner = "SquadManagerBotModuleCA";
		const int LeaseTicks = 150; // ScoutLeaseTicks = 3 x ScanInterval 50

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static string Section(string text, string from, string to)
		{
			var a = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), from);
			var b = text.IndexOf(to, a + from.Length, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), to);
			return text.Substring(a, b - a);
		}

		// One unit (key 1), tokens enforced, the exact-release row as on the master config.
		sealed class Leases : IBotUnitLeases
		{
			public readonly BotLeaseTable<int> Table = new(true, 0);
			public int Tick { get; set; }
			public bool Exact = true;

			public bool ExactReleases => Exact;
			public bool MissionCallers => true;

			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int ticks) => Table.TryClaim(1, owner, purpose, Tick, ticks);
			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int ticks, out long token) => Table.TryClaim(1, owner, purpose, Tick, ticks, out token);
			public BotLease? LeaseOf(Actor actor) => Table.LeaseOf(1, Tick);
			public void Release(Actor actor, string owner) => Table.Release(1, owner);
			public bool Release(Actor actor, string owner, long token) => Table.Release(1, owner, token, Tick);
			public bool IsClaimedByOther(Actor actor, string owner) => Table.IsClaimedByOther(1, owner, Tick);
			public bool Preempt(Actor actor, string owner, BotLeasePurpose purpose, int ticks) { Table.Preempt(1, owner, purpose, Tick, ticks); return true; }
			public bool Transfer(Actor actor, string owner, BotLeasePurpose purpose, int ticks) { Table.Transfer(1, owner, purpose, Tick, ticks); return true; }
		}

		// The squad manager's pool, as its three steps treat it.
		sealed class PoolModel
		{
			public readonly Leases Leases;
			public readonly Actor Unit = TestFixtures.Uninitialized.Actor();
			public readonly List<Actor> Pool = new();
			public readonly HashSet<Actor> Active = new();

			public PoolModel(Leases leases)
			{
				Leases = leases;
				Pool.Add(Unit);
				Active.Add(Unit);
			}

			// ReconcileSquadLeasesCore: the pool is unowned; an entry another module claimed leaves the pool and activeUnits.
			public void Sweep() => Pool.RemoveAll(a =>
			{
				if (!BotUnitLeases.IsClaimedByOther(Leases, a, SquadOwner))
					return false;

				Active.Remove(a);
				return true;
			});

			// Every draft site filters the pool by the same lease check (IsDefenderDraftable, StalemateEligible, StageIdlePool, WaveBar, PressureDirector).
			public List<Actor> Draft() => Pool.FindAll(a => !BotUnitLeases.IsClaimedByOther(Leases, a, SquadOwner));

			// FindNewUnits: an own unit not in activeUnits and claimed by no other owner is adopted (and lands in the pool when no squad takes it).
			public void FindNewUnits()
			{
				if (!Active.Contains(Unit) && !BotUnitLeases.IsClaimedByOther(Leases, Unit, SquadOwner))
				{
					Active.Add(Unit);
					Pool.Add(Unit);
				}
			}

			public int InPool => Pool.FindAll(a => a == Unit).Count;
		}

		// ---- N1 option (b) pins (a)-(c) ----

		[Test]
		public void AfterEndHeldTheUnitIsAdoptedWithinOneSquadPass()
		{
			// N1 (a).
			var leases = new Leases { Tick = 100 };
			var sm = new PoolModel(leases);
			Assert.That(BotUnitLeases.TryClaim(leases, sm.Unit, ScoutOwner, BotLeasePurpose.Scout, LeaseTicks, out var token), Is.True);
			Assert.That(token, Is.Not.EqualTo(0L), "the look claim carries a token");

			sm.Sweep();
			sm.FindNewUnits();
			Assert.That(sm.InPool, Is.EqualTo(0), "leased: out of the pool and not re-adopted");
			Assert.That(sm.Active, Does.Not.Contain(sm.Unit));

			leases.Tick = 200; // inside the lease (claimed at 100 for 150)
			BotMissionLease.EndHeld(leases, sm.Unit, ScoutOwner);
			Assert.That(leases.LeaseOf(sm.Unit), Is.Null, "EndHeld ends the scout's lease by its token");

			sm.Sweep();
			sm.FindNewUnits();
			Assert.That(sm.Active, Does.Contain(sm.Unit), "adopted by FindNewUnits in the next squad pass");
			Assert.That(sm.InPool, Is.EqualTo(1));
		}

		[Test]
		public void WithTheModuleDisabledMidLookTheLeaseExpiresAndTheUnitIsReadopted()
		{
			// N1 (b): no hook, no renewal: the lease runs out after ScoutLeaseTicks.
			var leases = new Leases { Tick = 100 };
			var sm = new PoolModel(leases);
			BotUnitLeases.TryClaim(leases, sm.Unit, ScoutOwner, BotLeasePurpose.Scout, LeaseTicks, out _);
			sm.Sweep();

			leases.Tick = 100 + LeaseTicks - 1;
			sm.Sweep();
			sm.FindNewUnits();
			Assert.That(sm.Active, Does.Not.Contain(sm.Unit), "still leased one tick before the expiry");

			leases.Tick = 100 + LeaseTicks;
			sm.Sweep();
			sm.FindNewUnits();
			Assert.That(sm.Active, Does.Contain(sm.Unit), "re-adopted once the lease expired");
			Assert.That(sm.InPool, Is.EqualTo(1));
		}

		[Test]
		public void TheUnitIsNeverInThePoolTwice()
		{
			// N1 (c): the claim leaves the entry in place (1), the sweep drops it (0), the adoption adds it once (1); the scout module never writes the pool.
			var leases = new Leases { Tick = 100 };
			var sm = new PoolModel(leases);
			BotUnitLeases.TryClaim(leases, sm.Unit, ScoutOwner, BotLeasePurpose.Scout, LeaseTicks, out _);
			Assert.That(sm.InPool, Is.EqualTo(1));
			sm.Sweep();
			Assert.That(sm.InPool, Is.EqualTo(0));
			BotMissionLease.EndHeld(leases, sm.Unit, ScoutOwner);
			sm.FindNewUnits();
			sm.FindNewUnits();
			Assert.That(sm.InPool, Is.EqualTo(1));

			var look = Source("mods/Cameo/Traits/BotModules/ScoutBotModule.LookUnit.cs");
			foreach (var banned in new[] { "idlePool.Add(", "idlePool.Remove(", "ReturnScoutToIdlePool(", "scouts.Add(" })
				Assert.That(look, Does.Not.Contain(banned), banned);
		}

		[Test]
		public void AClaimThenADraftPassInTheSameTickNeverDraftsTheUnit()
		{
			// Fable review 0cb456df note N1: between the claim and the next sweep the unit is still listed in the pool.
			var leases = new Leases { Tick = 100 };
			var sm = new PoolModel(leases);
			BotUnitLeases.TryClaim(leases, sm.Unit, ScoutOwner, BotLeasePurpose.Scout, LeaseTicks, out _);

			// Same tick, a draft site that runs BEFORE the sweep (StalemateTick does) filters by the lease itself.
			Assert.That(sm.Pool, Does.Contain(sm.Unit));
			Assert.That(sm.Draft(), Does.Not.Contain(sm.Unit));

			// Same tick, the role pass: the sweep first, then every draft.
			sm.Sweep();
			Assert.That(sm.Draft(), Does.Not.Contain(sm.Unit));

			// The real order and the real filters.
			var squad = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.cs");
			var tickBody = Section(squad, "void BotTickBody(IBot bot)", "DiagnosticTick();");
			Assert.That(tickBody.IndexOf("StalemateTick(bot);", StringComparison.Ordinal), Is.LessThan(tickBody.IndexOf("AssignRolesToIdleUnits(bot);", StringComparison.Ordinal)));
			Assert.That(tickBody.IndexOf("AssignRolesToIdleUnits(bot);", StringComparison.Ordinal), Is.LessThan(tickBody.IndexOf("StageIdlePool(bot);", StringComparison.Ordinal)));

			var roles = Section(squad, "void AssignRolesToIdleUnits(IBot bot)", "FindNewUnits(bot);");
			Assert.That(roles, Does.Contain("ReconcileSquadLeases();"), "the sweep runs before FindNewUnits and the drafts of the role pass");

			var sweep = Section(squad, "void ReconcileSquadLeasesCore(", "foreach (var squad in Squads)");
			Assert.That(sweep, Does.Contain("if (u.Actor == null || !BotUnitLeases.IsClaimedByOther(leases, u.Actor, LeaseOwner))"));
			Assert.That(sweep, Does.Contain("activeUnits.Remove(u.Actor);"));

			var find = Section(squad, "void FindNewUnits(IBot bot)", "InfantryRushDemand(bot);");
			Assert.That(find, Does.Contain("!activeUnits.Contains(a) && a.IsInWorld &&"));
			Assert.That(find, Does.Contain("!BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner));"));

			Assert.That(squad, Does.Contain("&& !IsNavalUnit(u.Actor) && !BotUnitLeases.IsClaimedByOther(leases, u.Actor, LeaseOwner);"), "defender draft");
			Assert.That(squad, Does.Contain("|| BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner))"), "staging draft");
			var stalemate = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.Stalemate.cs");
			Assert.That(stalemate, Does.Contain("return !BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner);"), "stalemate draft (runs before the sweep)");
		}

		// ---- K2: candidates, heartbeat ----

		static bool Eligible(bool squadOwned = false, bool claimedByOther = false, bool scoutType = false, bool armed = true, bool mobile = true,
			bool building = false, bool harvester = false, bool aircraft = false, bool naval = false, bool excluded = false, bool cannotBeOrdered = false) =>
			ScoutLookUnit.Eligible(cannotBeOrdered, squadOwned, claimedByOther, scoutType, armed, mobile, building, harvester, aircraft, naval, excluded);

		[Test]
		public void OnlyAFreeArmedGroundUnitIsBorrowed()
		{
			Assert.That(Eligible(), Is.True);
			Assert.That(Eligible(squadOwned: true), Is.False, "K2 (a): a squad-owned candidate is not borrowed, also with no live scout");
			Assert.That(Eligible(claimedByOther: true), Is.False, "a unit any other module leases (Emergency, Capture, Crate, Squad ...)");
			Assert.That(Eligible(aircraft: true), Is.False);
			Assert.That(Eligible(naval: true), Is.False);
			Assert.That(Eligible(harvester: true), Is.False);
			Assert.That(Eligible(building: true), Is.False);
			Assert.That(Eligible(armed: false), Is.False, "a combat unit");
			Assert.That(Eligible(mobile: false), Is.False);
			Assert.That(Eligible(scoutType: true), Is.False, "scout types belong to the scout path");
			Assert.That(Eligible(excluded: true), Is.False);
			Assert.That(Eligible(cannotBeOrdered: true), Is.False);
		}

		[Test]
		public void TheCheapestCandidateWinsAndTiesGoToTheLowerId()
		{
			Assert.That(ScoutLookUnit.Cheaper(500, 9, 700, 3), Is.True);
			Assert.That(ScoutLookUnit.Cheaper(700, 9, 500, 3), Is.False);
			Assert.That(ScoutLookUnit.Cheaper(500, 2, 500, 3), Is.True);
			Assert.That(ScoutLookUnit.Cheaper(500, 4, 500, 3), Is.False);
		}

		[Test]
		public void ALookStartsOnlyWithLeasesNoScoutNoLookAndAnUnseenInterestCell()
		{
			Assert.That(ScoutLookUnit.ShouldStart(true, true, 0, false, true), Is.True);
			Assert.That(ScoutLookUnit.ShouldStart(false, true, 0, false, true), Is.False, "row off");
			Assert.That(ScoutLookUnit.ShouldStart(true, false, 0, false, true), Is.False, "no lease service: the pool sweep cannot hide the unit (fail closed)");
			Assert.That(ScoutLookUnit.ShouldStart(true, true, 1, false, true), Is.False, "a scout is held");
			Assert.That(ScoutLookUnit.ShouldStart(true, true, 0, true, true), Is.False, "one look-unit per bot");
			Assert.That(ScoutLookUnit.ShouldStart(true, true, 0, false, false), Is.False, "no published unseen interest");
		}

		[Test]
		public void AFailedRenewEndsTheLookAndTheUnitGoesBack()
		{
			// K2 (b): another owner took the unit; the renewal is refused; the look ends (EndHeld is a no-op on a lease that is not ours) and the unit is the new
			// owner's. Once that lease ends, FindNewUnits re-adopts it.
			var leases = new Leases { Tick = 100 };
			var sm = new PoolModel(leases);
			BotUnitLeases.TryClaim(leases, sm.Unit, ScoutOwner, BotLeasePurpose.Scout, LeaseTicks, out var token);
			sm.Sweep();
			leases.Table.Preempt(1, "EmergencyModule", BotLeasePurpose.Emergency, 120, 200);

			leases.Tick = 150;
			var renewed = leases.TryClaim(sm.Unit, ScoutOwner, BotLeasePurpose.Scout, LeaseTicks);
			Assert.That(renewed, Is.False);
			Assert.That(ScoutLookUnit.EndReason(false, true, renewed, false, false, false, true, false), Is.EqualTo("lease_lost"));
			BotMissionLease.EndHeld(leases, sm.Unit, ScoutOwner);
			Assert.That(leases.LeaseOf(sm.Unit)?.Owner, Is.EqualTo("EmergencyModule"), "another owner's lease is never ended");

			leases.Table.Release(1, "EmergencyModule");
			sm.FindNewUnits();
			Assert.That(sm.Active, Does.Contain(sm.Unit));
			Assert.That(token, Is.Not.EqualTo(0L));
		}

		[Test]
		public void ALeaseTakenAfreshIsNotTheLookLease()
		{
			Assert.That(ScoutLookUnit.TokenMoved(5, 5), Is.False);
			Assert.That(ScoutLookUnit.TokenMoved(5, 9), Is.True);
			Assert.That(ScoutLookUnit.TokenMoved(0, 9), Is.False, "an unversioned service has no token to compare");
		}

		[Test]
		public void TheLookEndsInThisOrder()
		{
			Assert.That(ScoutLookUnit.EndReason(true, false, false, false, true, true, false, true), Is.EqualTo("gone"));
			Assert.That(ScoutLookUnit.EndReason(false, false, false, false, true, true, false, true), Is.EqualTo("row_off"));
			Assert.That(ScoutLookUnit.EndReason(false, true, true, true, true, true, false, true), Is.EqualTo("lease_lost"));
			Assert.That(ScoutLookUnit.EndReason(false, true, true, false, true, true, false, true), Is.EqualTo("scout_appeared"));
			Assert.That(ScoutLookUnit.EndReason(false, true, true, false, false, true, false, true), Is.EqualTo("done"));
			Assert.That(ScoutLookUnit.EndReason(false, true, true, false, false, false, false, true), Is.EqualTo("served"));
			Assert.That(ScoutLookUnit.EndReason(false, true, true, false, false, false, true, true), Is.EqualTo("aborted"));
			Assert.That(ScoutLookUnit.EndReason(false, true, true, false, false, false, true, false), Is.Null, "the look goes on");
		}

		// ---- wiring ----

		[Test]
		public void TheClaimIsLeaseOnlyAndEveryReleaseIsEndHeld()
		{
			var look = Source("mods/Cameo/Traits/BotModules/ScoutBotModule.LookUnit.cs");
			Assert.That(look, Does.Contain("if (!BotUnitLeases.TryClaim(leases, best, LeaseOwner, BotLeasePurpose.Scout, ScoutLeaseTicks, out var token))"));
			Assert.That(look, Does.Contain("var renewed = !gone && rowOn && leases.TryClaim(lookActor, LeaseOwner, BotLeasePurpose.Scout, ScoutLeaseTicks);"), "K2: its own heartbeat");
			Assert.That(look, Does.Contain("BotMissionLease.EndHeld(leases, actor, LeaseOwner);"));
			foreach (var banned in new[] { "BotMissionLease.End(", "EndExact(", "EndOwned(", ".Release(" })
				Assert.That(look, Does.Not.Contain(banned), banned);

			var scout = Source("mods/Cameo/Traits/BotModules/ScoutBotModule.cs");
			var heartbeat = Section(scout, "// LC1 heartbeat:", "var regions = ");
			Assert.That(heartbeat, Does.Contain("MaintainLookUnit(leases, world.WorldTick);"), "renewed right after the scout heartbeat, before any early return");
			Assert.That(scout, Does.Contain("ClaimScouts(bot);\n\t\t\tUpdateLookUnit(bot, leases, tick);"));
		}

		[Test]
		public void TheRowIsOffInCodeRegisteredAndHasItsSwitchGroup()
		{
			var scout = Source("mods/Cameo/Traits/BotModules/ScoutBotModule.cs");
			Assert.That(scout, Does.Contain("public readonly bool LookUnitEnabled = false;"));
			var look = Source("mods/Cameo/Traits/BotModules/ScoutBotModule.LookUnit.cs");
			Assert.That(look, Does.Contain("bool LookUnitOn => Info.LookUnitEnabled && !ablateLookUnit.Off(player, AblationIds.ScoutLookUnit);"));
			Assert.That(OpenRA.Mods.Cameo.Dev.AblationSpec.RegistryIds(), Does.Contain("scout_look_unit"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  scout_look_unit: capability"));
			Assert.That(switches, Does.Contain("      LookUnitEnabled: true"));
		}
	}
}
