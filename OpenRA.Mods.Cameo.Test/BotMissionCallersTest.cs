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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// UBA-LEASE-MIGRATE slice 1 (row lease_mission_callers): the callers of BeginMission (MCV retarget, harvester reassign, squad move) and of TryRenewExpected
	// (heartbeats). World-free: a fake service over the production lease table, plus source-shape asserts for the wiring.
	[TestFixture]
	public sealed class BotMissionCallersTest
	{
		const string Squad = "SquadManagerBotModuleCA";
		const string Harvest = "HarvesterBotModuleCA";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		sealed class Leases : IBotUnitLeases
		{
			public readonly BotLeaseTable<int> Table = new(true);
			public int Tick;
			public bool On;
			public int Begins;
			public bool RefuseBegin;
			public int Renews;
			public int Claims;

			public bool MissionCallers => On;

			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int ticks) => TryClaim(actor, owner, purpose, ticks, out _);

			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int ticks, out long token)
			{
				Claims++;
				return Table.TryClaim(1, owner, purpose, Tick, ticks, out token);
			}

			public bool TryRenewExpected(Actor actor, string owner, long expectedToken, BotLeasePurpose purpose, int ticks)
			{
				Renews++;
				return Table.TryRenewExpected(1, owner, expectedToken, purpose, Tick, ticks);
			}

			public bool BeginMission(Actor actor, string owner, long expectedToken, int ticks, out int revision)
			{
				Begins++;
				if (RefuseBegin)
				{
					revision = 0;
					return false;
				}

				return Table.BeginMission(1, owner, expectedToken, Tick, ticks, out revision);
			}

			public BotLease? LeaseOf(Actor actor) => Table.LeaseOf(1, Tick);
			public void Release(Actor actor, string owner) => Table.Release(1, owner);
			public bool Release(Actor actor, string owner, long token) => Table.Release(1, owner, token, Tick);
			public bool IsClaimedByOther(Actor actor, string owner) => Table.IsClaimedByOther(1, owner, Tick);
			public bool Preempt(Actor actor, string owner, BotLeasePurpose purpose, int ticks) { Table.Preempt(1, owner, purpose, Tick, ticks); return true; }
			public bool Transfer(Actor actor, string owner, BotLeasePurpose purpose, int ticks) { Table.Transfer(1, owner, purpose, Tick, ticks); return true; }
			public long TransferLease(Actor actor, string expectedOwner, long expectedToken, string newOwner, BotLeasePurpose purpose, int ticks) =>
				Table.Transfer(1, expectedOwner, expectedToken, newOwner, purpose, Tick, ticks);
		}

		// ---- the two callers ---------------------------------------------------------------------------------------------------------------------------

		[Test]
		public void BeginOnAHeldLeaseKeepsTheTokenAndRaisesTheRevisionOnlyWithTheRowOn()
		{
			foreach (var on in new[] { false, true })
			{
				var l = new Leases { On = on };
				Assert.That(BotMissionLease.Begin(l, null, Harvest, BotLeasePurpose.Harvest, 100), Is.True, "free unit: claimed");
				var first = l.LeaseOf(null).Value;
				Assert.That(first.Revision, Is.Zero, "a fresh lease starts at revision 0");

				l.Tick = 10;
				Assert.That(BotMissionLease.Begin(l, null, Harvest, BotLeasePurpose.Harvest, 100), Is.True);
				var second = l.LeaseOf(null).Value;
				Assert.That(second.Token, Is.EqualTo(first.Token), "the token is kept either way");
				Assert.That(second.Revision, Is.EqualTo(on ? 1 : 0), on ? "a new mission" : "off = a plain TryClaim renewal, as before");
				Assert.That((l.Begins, l.Claims), Is.EqualTo(on ? (1, 1) : (0, 2)));
				Assert.That(second.ExpiresTick, Is.EqualTo(110), "the expiry moves in both modes");
			}
		}

		[Test]
		public void ARefusedBeginOnAHeldLeaseNeverFallsBackToRenewingTheOldMission()
		{
			var l = new Leases { On = true };
			Assert.That(l.TryClaim(null, Harvest, BotLeasePurpose.Harvest, 100), Is.True);
			var original = l.LeaseOf(null).Value;
			var stamp = BotOrderStale.Stamp(original);
			l.Tick = 10;
			l.RefuseBegin = true;

			Assert.That(BotMissionLease.Begin(l, null, Harvest, BotLeasePurpose.Harvest, 100), Is.False, "the caller must not act as if the mission changed");
			Assert.That((l.Begins, l.Claims), Is.EqualTo((1, 1)), "no TryClaim after the refusal");
			Assert.That(l.LeaseOf(null).Value, Is.EqualTo(original), "not renewed, not re-revisioned");
			Assert.That(BotOrderStale.IsStale(Harvest, l.LeaseOf(null), stamp), Is.False, "nothing moved, so nothing is claimed to have moved");
		}

		[Test]
		public void BeginIsRefusedForAnotherOwnerAndNeverStealsTheUnit()
		{
			var l = new Leases { On = true };
			Assert.That(l.TryClaim(null, "Other", BotLeasePurpose.Harvest, 100), Is.True);
			Assert.That(BotMissionLease.Begin(l, null, Harvest, BotLeasePurpose.Harvest, 100), Is.False);
			Assert.That(l.LeaseOf(null).Value.Owner, Is.EqualTo("Other"));
			Assert.That(l.LeaseOf(null).Value.Revision, Is.Zero);
		}

		[Test]
		public void BeginForAnotherPurposeIsANewLeaseNotAMission()
		{
			var l = new Leases { On = true };
			Assert.That(l.TryClaim(null, Harvest, BotLeasePurpose.Scout, 100, out var scoutToken), Is.True);
			Assert.That(BotMissionLease.Begin(l, null, Harvest, BotLeasePurpose.Harvest, 100), Is.True);
			var now = l.LeaseOf(null).Value;
			Assert.That(now.Token, Is.Not.EqualTo(scoutToken), "a changed purpose is a new lease with a new token");
			Assert.That((l.Begins, now.Revision), Is.EqualTo((0, 0)));
		}

		[Test]
		public void RenewKeepsTokenAndRevisionAndFallsBackToTryClaim()
		{
			var l = new Leases { On = true };
			Assert.That(BotMissionLease.Renew(l, null, Squad, BotLeasePurpose.Squad, 100), Is.True, "free unit: claimed");
			Assert.That(l.Renews, Is.Zero, "nothing to renew yet");
			Assert.That(BotMissionLease.Begin(l, null, Squad, BotLeasePurpose.Squad, 100), Is.True);
			var held = l.LeaseOf(null).Value;
			l.Tick = 50;
			Assert.That(BotMissionLease.Renew(l, null, Squad, BotLeasePurpose.Squad, 100), Is.True);
			var renewed = l.LeaseOf(null).Value;
			Assert.That((renewed.Token, renewed.Revision, renewed.AcquiredTick), Is.EqualTo((held.Token, held.Revision, held.AcquiredTick)));
			Assert.That((renewed.ExpiresTick, l.Renews), Is.EqualTo((150, 1)));

			var off = new Leases { On = false };
			BotMissionLease.Renew(off, null, Squad, BotLeasePurpose.Squad, 100);
			BotMissionLease.Renew(off, null, Squad, BotLeasePurpose.Squad, 100);
			Assert.That((off.Renews, off.Begins), Is.EqualTo((0, 0)), "off: only TryClaim is ever called");
		}

		[Test]
		public void ANoServiceCallerSucceedsLikeTheOtherHelpers()
		{
			Assert.That(BotMissionLease.Begin(null, null, Squad, BotLeasePurpose.Squad, 10), Is.True);
			Assert.That(BotMissionLease.Renew(null, null, Squad, BotLeasePurpose.Squad, 10), Is.True);
		}

		// ---- it closes the stale-order case ------------------------------------------------------------------------------------------------------------

		[Test]
		public void AnOrderQueuedBeforeTheNewMissionIsStaleAndOneBeforeARenewalIsNot()
		{
			var l = new Leases { On = true };
			BotMissionLease.Begin(l, null, Harvest, BotLeasePurpose.Harvest, 100);
			var stamp = BotOrderStale.Stamp(l.LeaseOf(null).Value);

			l.Tick = 5;
			BotMissionLease.Renew(l, null, Harvest, BotLeasePurpose.Harvest, 100);
			Assert.That(BotOrderStale.IsStale(Harvest, l.LeaseOf(null), stamp), Is.False, "a plain renewal keeps the queued order valid");

			l.Tick = 6;
			BotMissionLease.Begin(l, null, Harvest, BotLeasePurpose.Harvest, 100);
			Assert.That(BotOrderStale.IsStale(Harvest, l.LeaseOf(null), stamp), Is.True, "the same token, a new mission: the old order is refused");

			var fresh = BotOrderStale.Stamp(l.LeaseOf(null).Value);
			Assert.That(BotOrderStale.IsStale(Harvest, l.LeaseOf(null), fresh), Is.False, "an order queued after the new mission goes through");
		}

		// ---- MCV retarget ------------------------------------------------------------------------------------------------------------------------------

		[Test]
		public void RetargetRaisesTheRevisionOfTheIssuersOwnExactLeaseOnly()
		{
			var issuer = ExpansionMcvLease.IssuerOwner;
			var l = new Leases { On = true };
			Assert.That(ExpansionMcvLease.Acquire(l, null, 100, out var token), Is.True);
			Assert.That(token, Is.Not.Zero);

			var wrong = token + 1;
			Assert.That(ExpansionMcvLease.Retarget(l, null, ref wrong, 100), Is.False, "not the lease the caller holds");
			Assert.That(wrong, Is.EqualTo(token + 1), "an unrelated token is left alone");
			var zero = 0L;
			Assert.That(ExpansionMcvLease.Retarget(l, null, ref zero, 100), Is.False, "token 0 never matches");
			var held = token;
			Assert.That(ExpansionMcvLease.Retarget(l, null, ref held, 100), Is.True);
			Assert.That(held, Is.EqualTo(token));
			var now = l.LeaseOf(null).Value;
			Assert.That((now.Owner, now.Token, now.Revision), Is.EqualTo((issuer, token, 1)));

			var off = new Leases { On = false };
			ExpansionMcvLease.Acquire(off, null, 100, out var offToken);
			Assert.That(ExpansionMcvLease.Retarget(off, null, ref offToken, 100), Is.False, "row off: nothing changes");
			Assert.That(offToken, Is.Not.Zero, "and the token is kept");
			Assert.That(off.LeaseOf(null).Value.Revision, Is.Zero);
		}

		[Test]
		public void RetargetNeverTouchesALeaseTheDemandOwnerStillHolds()
		{
			var l = new Leases { On = true };
			Assert.That(l.TryClaim(null, nameof(BaseBuilderBotModuleCA), BotLeasePurpose.McvExpansion, 100, out var token), Is.True);
			var held = token;
			Assert.That(ExpansionMcvLease.Retarget(l, null, ref held, 100), Is.False, "the handoff to the issuer is Acquire's job (a new token)");
			Assert.That(held, Is.EqualTo(token));
			Assert.That(l.LeaseOf(null).Value.Revision, Is.Zero);
		}

		[Test]
		public void TheExpansionHeartbeatIsAnExactRenewalWithTheRowOnAndFallsBackWhenTheLeaseWasLost()
		{
			var l = new Leases { On = true };
			ExpansionMcvLease.Acquire(l, null, 100, out var token);
			var held = token;
			ExpansionMcvLease.Retarget(l, null, ref held, 100);
			l.Tick = 30;
			Assert.That(ExpansionMcvLease.Acquire(l, null, 100, token, out var again), Is.True);
			var now = l.LeaseOf(null).Value;
			Assert.That((again, now.Token, now.Revision, now.ExpiresTick, l.Renews), Is.EqualTo((token, token, 1, 130, 1)), "token and revision kept");

			// The lease was replaced: the old token no longer matches, so the caller falls back to the old path (which renews what is there, as before).
			l.Table.Preempt(1, "Emergency", BotLeasePurpose.Mission, l.Tick, 50);
			Assert.That(ExpansionMcvLease.Acquire(l, null, 100, token, out var lost), Is.False, "a foreign lease: refused as before");
			Assert.That(lost, Is.Zero);

			var off = new Leases { On = false };
			ExpansionMcvLease.Acquire(off, null, 100, out var offToken);
			ExpansionMcvLease.Acquire(off, null, 100, offToken, out _);
			Assert.That(off.Renews, Is.Zero, "row off: TryClaim only");
		}

		[Test]
		public void ARefusedRetargetReleasesTheOldLeaseSoTheNextAcquireIsAFreshOneAndTheOldOrdersAreStale()
		{
			var l = new Leases { On = true };
			Assert.That(ExpansionMcvLease.Acquire(l, null, 100, out var token), Is.True);
			var stamp = BotOrderStale.Stamp(l.LeaseOf(null).Value);
			l.RefuseBegin = true;
			var held = token;

			Assert.That(ExpansionMcvLease.Retarget(l, null, ref held, 100), Is.False);
			Assert.That(held, Is.Zero, "the caller no longer holds that token");
			Assert.That(l.LeaseOf(null), Is.Null, "the old lease is gone, not renewed");

			Assert.That(ExpansionMcvLease.Acquire(l, null, 100, held, out var fresh), Is.True);
			Assert.That(fresh, Is.Not.EqualTo(token), "a new lease, a new token");
			Assert.That(BotOrderStale.IsStale(ExpansionMcvLease.IssuerOwner, l.LeaseOf(null), stamp), Is.True, "the order queued for the old site is refused");
		}

		// ---- squad move --------------------------------------------------------------------------------------------------------------------------------

		[Test]
		public void AUnitThatMovesBetweenSquadsBeginsANewMissionButAPlainEntryDoesNot()
		{
			var claimed = new HashSet<string>();
			var begun = new List<string>();
			var door = new SquadLeaseDoor<string>(claimed, _ => true, _ => { }, k => { begun.Add(k); return true; });

			door.Entered("a");
			Assert.That(begun, Is.Empty, "a first entry is an acquire, not a mission change");

			using (SquadLeaseDoor<string>.Move(door))
			{
				door.Left("a");
				door.Entered("a");
			}

			Assert.That(begun, Is.EqualTo(new[] { "a" }));
			Assert.That(door.Moves, Is.EqualTo(1));

			door.Left("a");
			Assert.That(begun, Has.Count.EqualTo(1), "a release is not a new mission");

			var noCallback = new SquadLeaseDoor<string>(new HashSet<string>(), _ => true, _ => { });
			noCallback.Entered("b");
			using (SquadLeaseDoor<string>.Move(noCallback))
			{
				noCallback.Left("b");
				noCallback.Entered("b");
			}

			Assert.That(noCallback.Moves, Is.EqualTo(1), "no callback: exactly the old behaviour");
		}

		[Test]
		public void ARefusedNewMissionEndsTheOldLeaseAndClaimsAgainInsteadOfKeepingIt()
		{
			var claimed = new HashSet<string>();
			var calls = new List<string>();
			var door = new SquadLeaseDoor<string>(claimed, k => { calls.Add("claim " + k); return true; }, k => calls.Add("release " + k), k => { calls.Add("begin " + k); return false; });

			door.Entered("a");
			calls.Clear();
			using (SquadLeaseDoor<string>.Move(door))
			{
				door.Left("a");
				door.Entered("a");
			}

			Assert.That(calls, Is.EqualTo(new[] { "begin a", "release a", "claim a" }), "refused: old lease ended, a fresh one claimed (new token)");
			Assert.That(claimed, Is.EquivalentTo(new[] { "a" }));
			Assert.That(door.Moves, Is.Zero, "not counted as a kept-lease move");
			Assert.That(door.Releases, Is.EqualTo(1));
		}

		[Test]
		public void TheAdapterResolvesTheRegistryForTheBeginCallback()
		{
			var claimed = new HashSet<string>();
			var calls = new List<string>();
			var adapter = new SquadLeaseAdapter<string, object>(claimed, () => "reg", (_, _) => true, (_, _) => { }, (r, k) => { calls.Add(k); return true; });
			adapter.Entered("u");
			using (SquadLeaseDoor<string>.Move(adapter.Door))
			{
				adapter.Left("u");
				adapter.Entered("u");
			}

			Assert.That(calls, Is.EqualTo(new[] { "u" }));
		}

		// ---- slice 2: ending a lease ---------------------------------------------------------------------------------------------------------------

		[Test]
		public void EndReleasesOnlyTheLeaseTheOwnerHoldsForThatPurposeWithTheRowOn()
		{
			var l = new Leases { On = true };
			l.TryClaim(null, Squad, BotLeasePurpose.Squad, 100);
			BotMissionLease.End(l, null, Squad, BotLeasePurpose.Squad);
			Assert.That(l.LeaseOf(null), Is.Null, "the squad lease is ended");

			l.TryClaim(null, Squad, BotLeasePurpose.Scout, 100, out var scoutToken);
			BotMissionLease.End(l, null, Squad, BotLeasePurpose.Squad);
			Assert.That(l.LeaseOf(null).Value.Token, Is.EqualTo(scoutToken), "a lease held for another purpose is not ours to end here");

			l.Table.Preempt(1, "Emergency", BotLeasePurpose.Mission, 0, 100);
			BotMissionLease.End(l, null, Squad, BotLeasePurpose.Squad);
			Assert.That(l.LeaseOf(null).Value.Owner, Is.EqualTo("Emergency"), "a lease another owner holds is never dropped");
		}

		[Test]
		public void EndWithTheRowOffIsTheLegacyOwnerOnlyRelease()
		{
			var l = new Leases { On = false };
			l.TryClaim(null, Squad, BotLeasePurpose.Scout, 100);
			BotMissionLease.End(l, null, Squad, BotLeasePurpose.Squad);
			Assert.That(l.LeaseOf(null), Is.Null, "as before: whatever the owner held is released");
			Assert.DoesNotThrow(() => BotMissionLease.End(null, null, Squad, BotLeasePurpose.Squad));
		}

		[Test]
		public void ARolledBackStalemateClaimNeverDropsAnotherPurposeOfTheOwner()
		{
			var l = new Leases { On = true };
			l.TryClaim(null, Squad, BotLeasePurpose.Scout, 100, out var scoutToken);
			var acquired = new List<Actor> { null };
			Assert.That(StalemateLeasePlanCA.Rollback(l, Squad, acquired), Is.False, "the Scout lease is not this plan's claim: it stays and the plan reports it unresolved");
			Assert.That(l.LeaseOf(null).Value.Token, Is.EqualTo(scoutToken));
		}

		// ---- wiring ------------------------------------------------------------------------------------------------------------------------------------

		[Test]
		public void TheRowIsOffInCodeArmedInTheGenericYamlAndHasAnAblationId()
		{
			var registry = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			Assert.That(registry, Does.Contain("public readonly bool MissionCallers = false;"));
			Assert.That(registry, Does.Contain("Info.MissionCallers && !ablateMissionCallers.Off(player, AblationIds.LeaseMissionCallers)"));
			Assert.That(AblationIds.LeaseMissionCallers, Is.EqualTo("lease_mission_callers"));
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("MissionCallers: true"));
		}

		[Test]
		public void TheMigratedSitesCallTheHelpersAndNothingElseChangedItsClaim()
		{
			var harvester = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.cs");
			Assert.That(harvester, Does.Contain("if (!BotMissionLease.Begin(leases, actor, owner, BotLeasePurpose.Harvest, Info.LogisticsReassignCooldownTicks))"), "a refused new mission skips the re-route");

			var squad = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.cs");
			Assert.That(squad, Does.Contain("BotMissionLease.Renew(leases, a, LeaseOwner, BotLeasePurpose.Squad, LeaseHeartbeatTicks())"));
			Assert.That(squad, Does.Contain("SquadDoorRegistry, SquadDoorClaim, SquadDoorRelease, SquadDoorBegin"));
			Assert.That(squad, Does.Contain("bool SquadDoorBegin(IBotUnitLeases leases, Actor actor) => BotMissionLease.Begin(leases, actor, LeaseOwner, BotLeasePurpose.Squad"));

			Assert.That(squad, Does.Not.Contain("leases.Release(a, LeaseOwner)").And.Not.Contain("leases.Release(u.Actor, LeaseOwner)").And.Not.Contain("leases?.Release(u.Actor, LeaseOwner)"));
			Assert.That(squad.Split("BotMissionLease.EndOwned(leases, ").Length - 1, Is.EqualTo(3), "reconcile, dismiss and the M13 response release (S1: EndOwned, row off = End for the Squad purpose)");
			Assert.That(Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.AggTeam.cs"), Does.Contain("BotMissionLease.EndOwned(leases, u.Actor, LeaseOwner, BotLeasePurpose.Squad)"));
			Assert.That(Source("mods/CA/Traits/BotModules/Squads/StalemateLeasePlanCA.cs"), Does.Contain("BotMissionLease.End(leases, acquired[i], owner, BotLeasePurpose.Squad)"));

			var baseBuilder = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(baseBuilder, Does.Contain("ExpansionMcvLease.Retarget(BotUnitLeases.Of(player), expandActor, ref demand.LeaseToken, Info.ExpansionDemandIdleTicks)"));
			Assert.That(baseBuilder, Does.Contain("Info.ExpansionDemandIdleTicks, demand.LeaseToken, out var heartbeatToken)"));
			Assert.That(baseBuilder, Does.Contain("Info.ExpansionDemandIdleTicks, demand.LeaseToken, out var postedToken)"));
		}

		[Test]
		public void TheDefaultMemberKeepsAnImplementerWithoutTheRowOnTheOldPath()
		{
			IBotUnitLeases plain = new NoRow();
			Assert.That(plain.MissionCallers, Is.False);
			Assert.That(BotMissionLease.Begin(plain, null, Squad, BotLeasePurpose.Squad, 10), Is.True);
			Assert.That(((NoRow)plain).Claims, Is.EqualTo(1), "only TryClaim was called");
		}

		sealed class NoRow : IBotUnitLeases
		{
			public int Claims;
			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) { Claims++; return true; }
			public void Release(Actor actor, string owner) { }
			public bool IsClaimedByOther(Actor actor, string owner) => false;
			public BotLease? LeaseOf(Actor actor) => new BotLease(Squad, BotLeasePurpose.Squad, 0, 100, 7);
			public bool Preempt(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) => true;
			public bool Transfer(Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks) => true;
		}
	}
}
