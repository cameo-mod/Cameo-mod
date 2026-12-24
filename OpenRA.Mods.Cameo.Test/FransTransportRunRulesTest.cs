#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Fransbot.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// S23 ruling item 8: the engineer transport run. Transport destroyed, blocked unload, cargo reservation, aborted capture, return to the previous owner.
	// The decisions are pure rules the transport commander calls (FransTransportRunRules.cs); the source pins prove the commander goes through them
	// (no World fixture exists for the commander). The live path (an APC and a landing craft carrying an engineer) is proved by the DEV playtest log lines pinned below.
	[TestFixture]
	public sealed class FransTransportRunRulesTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string what) => text.Split(new[] { what }, StringSplitOptions.None).Length - 1;

		static string Code(string text) => string.Join("\n", text.Split('\n').Select(line =>
		{
			var i = line.IndexOf("//", StringComparison.Ordinal);
			return i >= 0 ? line[..i] : line;
		}));

		static string Section(string text, string from, string to)
		{
			var a = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), from);
			var b = text.IndexOf(to, a + from.Length, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), to);
			return text.Substring(a, b - a);
		}

		static string Frans() => Code(Source("mods/Fransbot/Traits/FransTransportCommanderBotModule.cs"));

		// ---- cargo reservation ----

		[Test]
		public void TheFirstOwnerKeepsTheCraftAndOnlyTheOwnerReleasesIt()
		{
			var reservations = new Dictionary<string, string>();
			Assert.That(TransportReservationRules.TryReserve(reservations, "apc", "run1"), Is.True);
			Assert.That(TransportReservationRules.TryReserve(reservations, "apc", "run1"), Is.True, "asking again as the owner");
			Assert.That(TransportReservationRules.TryReserve(reservations, "apc", "run2"), Is.False, "a second run cannot take a reserved craft");
			Assert.That(reservations["apc"], Is.EqualTo("run1"));

			Assert.That(TransportReservationRules.Release(reservations, "apc", "run2"), Is.False, "another owner's reservation is never released");
			Assert.That(reservations, Has.Count.EqualTo(1));
			Assert.That(TransportReservationRules.Release(reservations, "apc", "run1"), Is.True);
			Assert.That(reservations, Is.Empty);
			Assert.That(TransportReservationRules.Release(reservations, "apc", "run1"), Is.False, "a second release is a no-op");
			Assert.That(TransportReservationRules.TryReserve(reservations, "apc", "run2"), Is.True, "free again");
		}

		[Test]
		public void ANullCraftOrOwnerReservesNothing()
		{
			var reservations = new Dictionary<string, string>();
			Assert.That(TransportReservationRules.TryReserve(reservations, null, "run1"), Is.False);
			Assert.That(TransportReservationRules.TryReserve(reservations, "apc", null), Is.False);
			Assert.That(TransportReservationRules.Release(reservations, null, "run1"), Is.False);
			Assert.That(TransportReservationRules.Release(reservations, "apc", null), Is.False);
			Assert.That(reservations, Is.Empty);
		}

		[Test]
		public void TheCommanderReservesThroughTheRules()
		{
			var frans = Frans();
			Assert.That(Section(frans, "bool TryReserveTransport(Actor transport, Actor owner)", "\n\t\t}\n"),
				Does.Contain("if (!IsLiveOwnedTransport(transport) || owner == null)\n\t\t\t\treturn false;").And.Contain("return TransportReservationRules.TryReserve(transportReservations, transport, owner);"));
			Assert.That(Section(frans, "void ReleaseTransportReservation(Actor transport, Actor owner)", "\n\t\t}\n"),
				Does.Contain("TransportReservationRules.Release(transportReservations, transport, owner);"));
			Assert.That(Count(frans, "transportReservations["), Is.Zero, "no write to the reservation table outside the rules");
			Assert.That(Count(frans, "transportReservations.Remove("), Is.Zero);
		}

		// ---- aborted capture ----

		[Test]
		public void AnAbortIsHonouredOnceForTheCurrentRunOnly()
		{
			// known, isRun, alreadyRequested, identityMatches, retreatingOrHandoff, anyLoaded
			Assert.That(TransportAbortRules.Decide(true, true, false, true, false, true), Is.EqualTo(TransportAbortStep.Retreat), "aboard: retreat and unload at a safe cell");
			Assert.That(TransportAbortRules.Decide(true, true, false, true, false, false), Is.EqualTo(TransportAbortStep.Release), "nobody aboard: released at once");

			Assert.That(TransportAbortRules.Decide(false, true, false, true, false, true), Is.EqualTo(TransportAbortStep.Refuse), "unknown passenger");
			Assert.That(TransportAbortRules.Decide(true, false, false, true, false, true), Is.EqualTo(TransportAbortStep.Refuse), "not a run");
			Assert.That(TransportAbortRules.Decide(true, true, true, true, false, true), Is.EqualTo(TransportAbortStep.Refuse), "a second request");
			Assert.That(TransportAbortRules.Decide(true, true, false, false, false, true), Is.EqualTo(TransportAbortStep.Refuse), "a stale run identity");
			Assert.That(TransportAbortRules.Decide(true, true, false, true, true, true), Is.EqualTo(TransportAbortStep.Refuse), "already retreating or handing off");
		}

		[Test]
		public void TheCommanderAbortsThroughTheRule()
		{
			var abort = Section(Frans(), "bool AbortRun(", "\n\t\t}\n");
			Assert.That(abort, Does.Contain("var step = TransportAbortRules.Decide(known, isRun, isRun && mission.AbortRequested, isRun && RunIdentity(mission) == runIdentity,"));
			Assert.That(abort, Does.Contain("if (step == TransportAbortStep.Refuse)\n\t\t\t\treturn false;\n\n\t\t\tmission.AbortRequested = true;"));
			Assert.That(abort, Does.Contain("if (step == TransportAbortStep.Retreat)\n\t\t\t\tBeginRetreat(bot, mission, \"owner abort: \" + reason);\n\t\t\telse\n\t\t\t\tEndRunMission(bot, mission, BotMissionAttemptState.Released, \"aborted\");"));
		}

		// ---- blocked unload ----

		[Test]
		public void ABlockedUnloadCellWaitsAndNeverOrders()
		{
			// due, canUnloadNow, craftIdle
			Assert.That(TransportUnloadRules.Step(false, true, true), Is.EqualTo(TransportUnloadStep.Wait), "not due: inside the retry interval");
			Assert.That(TransportUnloadRules.Step(true, false, true), Is.EqualTo(TransportUnloadStep.Wait), "the cell is blocked (or nobody is aboard): no order, asked again next tick");
			Assert.That(TransportUnloadRules.Step(true, true, false), Is.EqualTo(TransportUnloadStep.HoldFire), "still moving: hold fire, no order yet");
			Assert.That(TransportUnloadRules.Step(true, true, true), Is.EqualTo(TransportUnloadStep.Order));
		}

		[Test]
		public void TheCommanderUnloadsThroughTheRuleAndABlockedRunRetreatsOnItsTimeout()
		{
			var frans = Frans();
			var drop = Section(frans, "void ManageRunDrop(", "\n\t\t}\n");
			Assert.That(drop, Does.Contain("var step = TransportUnloadRules.Step(due, canUnloadNow, canUnloadNow && transport.IsIdle);\n\t\t\tif (step == TransportUnloadStep.Wait)\n\t\t\t\treturn;"));
			Assert.That(drop, Does.Contain("if (step == TransportUnloadStep.HoldFire)\n\t\t\t\treturn;\n\n\t\t\tmission.NextUnloadRetryTick = world.WorldTick + Info.UnloadRetryInterval;\n\t\t\tbot.QueueOrder(new Order(\"Unload\", transport, false));"));
			Assert.That(Count(drop, "new Order(\"Unload\""), Is.EqualTo(1));

			// The recovery of a cell that stays blocked: the loaded timeout of the mission starts the retreat to another unload cell.
			Assert.That(frans, Does.Contain("bool TryFindRetreatDrop(TransportMission mission, bool requireNonCritical, out CPos"));
			Assert.That(frans, Does.Contain("EndRunMission(bot, mission, BotMissionAttemptState.Failed, \"timeout\");"));
		}

		// ---- transport destroyed, and the return of every engineer to its previous owner ----

		[Test]
		public void ALostCraftEndsTheWholeRunAtOnce()
		{
			var frans = Frans();
			var lost = Section(frans, "void EndLostTransport(IBot bot, TransportMission mission, string reason)", "\n\t\t}\n");
			Assert.That(lost, Does.Contain("if (mission.IsRunMission)"));
			Assert.That(lost, Does.Contain("EndRunMission(bot, mission, TransportLossRules.EndState, reason);\n\t\t\t\treturn;"));
			Assert.That(TransportLossRules.EndState, Is.EqualTo(BotMissionAttemptState.Failed));

			// The five places a loaded or moving mission finds its craft gone all go through it: move, begin drop, begin retreat, retreat, retreat timeout.
			Assert.That(Count(frans, "EndLostTransport(bot, mission, TransportLossRules."), Is.EqualTo(5));
			foreach (var method in new[] { "void ManageMove(IBot bot, TransportMission mission)", "void BeginDrop(IBot bot, TransportMission mission)",
				"void BeginRetreat(IBot bot, TransportMission mission, string reason)", "void ManageRetreat(IBot bot, TransportMission mission)",
				"void ManageRetreatTimeout(IBot bot, TransportMission mission)" })
				Assert.That(Section(frans, method, "\n\t\t}\n"), Does.Contain("EndLostTransport(bot, mission, TransportLossRules."), method);
		}

		[Test]
		public void ARunRetreatsWhileAnyEngineerIsAboard()
		{
			// isRun, leadLoaded, anyRunPassengerLoaded
			Assert.That(TransportLossRules.SomeoneAboard(true, false, true), Is.True, "the lead is out, another engineer is aboard: the run still retreats and unloads");
			Assert.That(TransportLossRules.SomeoneAboard(true, true, false), Is.False, "a run reads its legs, not the lead flag");
			Assert.That(TransportLossRules.SomeoneAboard(true, false, false), Is.False);
			Assert.That(TransportLossRules.SomeoneAboard(false, true, false), Is.True, "a non-run mission reads its one passenger");
			Assert.That(TransportLossRules.SomeoneAboard(false, false, true), Is.False);

			Assert.That(Section(Frans(), "void BeginRetreat(IBot bot, TransportMission mission, string reason)", "\n\t\t}\n"), Does.Contain(
				"if (!ValidateAssignedTransport(mission) || !TransportLossRules.SomeoneAboard(mission.IsRunMission, IsPassengerLoaded(mission), mission.IsRunMission && AnyRunPassengerLoaded(mission)))"));
		}

		[Test]
		public void EndingARunReturnsEveryEngineersLeaseAndEntry()
		{
			var end = Section(Frans(), "void EndRunMission(IBot bot, TransportMission mission, BotMissionAttemptState state, string reason)", "\n\t\t}\n");
			Assert.That(end, Does.Contain("BotMissionLease.EndExact(legLeases, leg.Passenger, LeaseOwner, BotLeasePurpose.Mission);\n\t\t\t\tif (release == TransportLegRelease.LeaseAndEntry)\n\t\t\t\t\tmissions.Remove(leg.Passenger);\n\t\t\t}"));
			Assert.That(TransportLossRules.LegReleaseFor(true, true), Is.EqualTo(TransportLegRelease.LeaseAndEntry));
			Assert.That(TransportLossRules.LegReleaseFor(true, false), Is.EqualTo(TransportLegRelease.Skip), "a newer run's entry: nothing is touched");
			Assert.That(TransportLossRules.LegReleaseFor(false, false), Is.EqualTo(TransportLegRelease.LeaseOnly), "no entry: our ride lease is still ended, nothing is removed");

			// S24 item 5: idempotent (a second call finds no legs) and qualified by the run (a leg that now belongs to a newer run is skipped before any release).
			Assert.That(end, Does.Contain("if (mission.RunLegs == null)\n\t\t\t\treturn;"));
			Assert.That(end, Does.Contain("mission.RunLegs = null;"));
			var guard = end.IndexOf("var release = TransportLossRules.LegReleaseFor(missions.TryGetValue(leg.Passenger, out var current), ReferenceEquals(current, mission));\n\t\t\t\tif (release == TransportLegRelease.Skip)\n\t\t\t\t\tcontinue;", StringComparison.Ordinal);
			Assert.That(guard, Is.GreaterThan(0));
			Assert.That(end.IndexOf("BotMissionLease.EndExact(", StringComparison.Ordinal), Is.GreaterThan(guard), "no release before the ownership test");
			Assert.That(end, Does.Contain("ReleaseTransport(mission);"));
			Assert.That(end, Does.Contain("BotMissionLog.Write(new BotMissionRecord"), "one final record per run");
		}

		[Test]
		public void ALateCleanupOfAnOldRunNeverReleasesANewerRunsLeg()
		{
			Assert.That(TransportLossRules.OwnsLeg(true, true), Is.True, "the engineer's entry is this run");
			Assert.That(TransportLossRules.OwnsLeg(true, false), Is.False, "the engineer joined a newer run: its entry and lease are left alone");
			Assert.That(TransportLossRules.OwnsLeg(false, false), Is.False, "already handed back and released");

			// The same walk as EndRunMission over a table of entries: old run R1 still lists engineer 7, who was delivered and then joined run R2.
			var entries = new Dictionary<int, string> { [5] = "R1", [7] = "R2" };
			var released = new List<int>();
			foreach (var engineer in new[] { 5, 7 })
				if (TransportLossRules.OwnsLeg(entries.TryGetValue(engineer, out var run), run == "R1"))
				{
					released.Add(engineer);
					entries.Remove(engineer);
				}

			Assert.That(released, Is.EqualTo(new[] { 5 }));
			Assert.That(entries, Is.EqualTo(new Dictionary<int, string> { [7] = "R2" }), "R2 keeps its engineer");
		}

		[Test]
		public void HandoffRefusalsAreLocalAndCommitStillRuns()
		{
			var frans = Source("mods/Fransbot/Traits/FransTransportCommanderBotModule.cs");
			Assert.That(frans.Split("var handoffMiss = default(HandoffMiss);").Length, Is.EqualTo(3));
			Assert.That(frans, Does.Contain("ReferenceEquals(miss.Topology, topology) && miss.Cell == cell && miss.Radius == radius"));
			Assert.That(frans, Does.Contain("if (HasNearbyAmphibiousHandoff(cell, radius))"));
			Assert.That(frans, Does.Contain("if (!TryAssignExistingTransport(bot, mission))"));
			Assert.That(frans, Does.Contain("RequestBestTransport(bot, mission, landPathAvailable: true);"));
			Assert.That(frans, Does.Contain("ENG-COMMIT-SPLIT-01"));
		}

		[Test]
		public void TypeWalkKeepsEligibilityLiveAndDoesNotShareAcrossPasses()
		{
			var frans = Frans();
			Assert.That(frans.Split("ILookup<string, Actor> byType = null;").Length, Is.EqualTo(4));
			Assert.That(frans.Split("FindAvailableTransports(type, ref byType)").Length, Is.EqualTo(4));
			Assert.That(frans.Split("ILookup<string, ProductionQueue> byCategory = null;").Length, Is.EqualTo(3));
			Assert.That(frans, Does.Contain("byCategory ??= AIUtils.FindQueuesByCategory(player)"));
			Assert.That(frans, Does.Contain("q.BuildableItems().Any(item => item.Name == type)"));
			Assert.That(frans, Does.Contain("return byType[type]"));
			Assert.That(frans, Does.Contain("!transportReservations.ContainsKey(a)"));
			Assert.That(frans, Does.Contain("!BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner)"));
			Assert.That(frans, Does.Contain("!cargo.IsTraitDisabled && cargo.IsEmpty()"));
			Assert.That(frans, Does.Contain(".OrderBy(a => a.ActorID)"));
		}

		[Test]
		public void StartableCraftReusesOnlyItsOwnPotentialLookup()
		{
			var probe = Section(Frans(), "bool FindStartableCraft(", "List<CPos> PlanJourney(");
			Assert.That(Count(probe, "byType ="), Is.EqualTo(1));
			Assert.That(probe, Does.Contain("PotentialWithLookup(passengers[0], targets[0], landPathAvailable: true, reusableRoundTrip: false, out var existing, captureCommit: false, ref byType)"));
			Assert.That(probe, Does.Contain("FindAvailableTransports(type, ref byType)"));
			Assert.That(probe, Does.Contain("TryGetCachedOrPlanTransport(probe, transport, planningPass, out var plan) && ConstraintsAllow(probe, transport, plan)"));
		}

		[Test]
		public void PotentialMissExpiresAndSupplyReopensImmediately()
		{
			var cell = new CPos(74, 85);
			var miss = new OpenRA.Mods.Common.Traits.FransTransportCommanderBotModule.PotentialMiss(309, cell, "e6", 1500);
			Assert.That(miss.Matches(309, cell, "e6", 1499), Is.True);
			Assert.That(miss.Matches(309, cell, "e6", 1500), Is.False);
			Assert.That(miss.Matches(565, cell, "e6", 1), Is.False);
			Assert.That(miss.Matches(309, new CPos(75, 85), "e6", 1), Is.False);
			Assert.That(miss.Matches(309, cell, "other", 1), Is.False);
			Assert.That(OpenRA.Mods.Common.Traits.FransTransportCommanderBotModule.PotentialMiss.StillEmpty(false, false), Is.True);
			Assert.That(OpenRA.Mods.Common.Traits.FransTransportCommanderBotModule.PotentialMiss.StillEmpty(true, false), Is.False);
			Assert.That(OpenRA.Mods.Common.Traits.FransTransportCommanderBotModule.PotentialMiss.StillEmpty(false, true), Is.False);
			Assert.That(Frans().Split("captureCommit: true").Length, Is.EqualTo(2));
		}

		// ---- the DEV lines the playtest reads: embark, unload, hand-back, loss ----

		[Test]
		public void ThePlaytestLinesExist()
		{
			var frans = Source("mods/Fransbot/Traits/FransTransportCommanderBotModule.cs");
			Assert.That(frans, Does.Contain("capture RUN {1} EMBARKED {2} engineer(s) in {3} {4}; moving to the drop."));
			Assert.That(frans, Does.Contain("capture RUN {1} unloaded {2}/{3} passengers from {4}; each delivered engineer is handed back for its own target."));
			Assert.That(frans, Does.Contain("capture RUN {1} LOST its transport ({2}); every engineer is released and handed back at once."));
			Assert.That(Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs"), Does.Contain("ENG transport HAND-BACK engineer {a.ActorID} delivered at {a.Location} -> capture"));
		}
	}
}
