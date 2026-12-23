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
using System.Linq;
using NUnit.Framework;
using OpenRA.Activities;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// REPAIR-QUEUE-HUMAN-01 (P1): one queue per depot for all players. The ledger and the numbers run here; the parts that need
	// actors are source pins.
	[TestFixture]
	public class RepairPadServiceTest
	{
		const string Service = "OpenRA.Mods.CA/Traits/World/RepairPadService.cs";
		const string Waiting = "OpenRA.Mods.CA/Activities/WaitForRepairPad.cs";
		const string Numbers = "OpenRA.Mods.CA/Traits/Player/RepairPadOwnerNumbers.cs";
		const string Dispatch = "OpenRA.Mods.CA/Traits/BotModules/RepairDispatchCA.cs";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;
			Assert.That(dir, Is.Not.Null, "repo root (mod.config) not found");
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), from);
			var end = text.IndexOf(to, start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), to);
			return text.Substring(start, end - start);
		}

		static RepairDepotLedger Queue(int units)
		{
			var ledger = new RepairDepotLedger(7, false);
			for (var id = 1; id <= units; id++)
				Assert.That(ledger.Enqueue((uint)id, 0, 1), Is.True);

			return ledger;
		}

		static int EtaById(RepairQueueEntry e) => (int)e.UnitId * 100;

		// ---- losing the pad

		[Test]
		public void AHolderThatLosesThePadStaysQueuedAndIsPassedOverUntilItsTime()
		{
			var ledger = Queue(2);
			Assert.That(ledger.Promote(1, 1500, EtaById).UnitId, Is.EqualTo(1u));

			ledger.Suspend(1, 160);
			Assert.That(ledger.Active, Is.Null);
			Assert.That(ledger.Contains(1), Is.True);
			Assert.That(ledger.Promote(10, 1500, EtaById).UnitId, Is.EqualTo(2u), "the next one, although unit 1 is nearer");
			Assert.That(ledger.Rebalance(159, 1500, 0, EtaById), Is.False, "unit 1 may not take it back yet");
			Assert.That(ledger.Rebalance(160, 1500, 0, EtaById), Is.True, "now it may");
			Assert.That(ledger.Active.UnitId, Is.EqualTo(1u));
		}

		[Test]
		public void ALoneSuspendedUnitGetsThePadBackWhenItsTimeIsOver()
		{
			var ledger = Queue(1);
			ledger.Promote(1, 1500, EtaById);
			ledger.Suspend(1, 160);

			Assert.That(ledger.Promote(159, 1500, EtaById), Is.Null);
			Assert.That(ledger.Promote(160, 1500, EtaById).UnitId, Is.EqualTo(1u));
		}

		[Test]
		public void AUnitThatLostThePadDoesNotCountAsOverdueForTheTimeBefore()
		{
			var ledger = Queue(2);
			ledger.Promote(1, 1500, EtaById);
			ledger.Suspend(1, 2000);

			Assert.That(ledger.Promote(2000, 1500, EtaById).UnitId, Is.EqualTo(2u), "unit 2 has waited 2000 ticks, unit 1 none");
			Assert.That(ledger.Active.PromotedOverdue, Is.True);
		}

		[Test]
		public void LeavingTheQueueDoesNotShortenTheWaitingTime()
		{
			var ledger = Queue(1);
			ledger.Promote(1, 1500, EtaById);
			ledger.Suspend(1, 600);

			Assert.That(ledger.Remove(1), Is.True);
			Assert.That(ledger.Remove(1), Is.False);
			Assert.That(ledger.CanEnqueue(1, 599), Is.False);
			Assert.That(ledger.CanEnqueue(1, 600), Is.True);
		}

		[Test]
		public void ThePadTimeEndsOnlyAfterTheLimitWithoutProgress()
		{
			var ledger = Queue(1);
			Assert.That(ledger.IsJammed(9999, 100), Is.False, "nobody holds the pad");
			ledger.Promote(10, 1500, EtaById);
			Assert.That(ledger.IsJammed(110, 100), Is.False);
			Assert.That(ledger.IsJammed(111, 100), Is.True);
			ledger.NoteProgress(1, 111);
			Assert.That(ledger.IsJammed(211, 100), Is.False);
		}

		[Test]
		public void TheLowestFreeWaitSlotIsUsedAgain()
		{
			var ledger = Queue(4);
			ledger.Remove(3);
			ledger.Remove(2);
			ledger.Enqueue(5, 1, 1);
			ledger.Enqueue(6, 1, 1);
			ledger.Enqueue(7, 1, 1);

			Assert.That(ledger.Entries.Select(e => (e.UnitId, e.Slot)), Is.EqualTo(new[] { (1u, 0), (4u, 3), (5u, 1), (6u, 2), (7u, 4) }));
		}

		// ---- the owner's numbers

		[Test]
		public void TheNumbersTravelUnchanged()
		{
			var numbers = new RepairPadNumbers(1200, 55, 3000, 450);
			Assert.That(numbers.Encode(), Is.EqualTo("1200,55,3000,450"));
			Assert.That(RepairPadNumbers.TryParse(numbers.Encode(), out var read), Is.True);
			Assert.That(read, Is.EqualTo(numbers));
		}

		[Test]
		public void TheNumbersAreClampedToTheirRangesWhenTheyArrive()
		{
			Assert.That(RepairPadNumbers.TryParse("1,-5,1,-1", out var low), Is.True);
			Assert.That(low, Is.EqualTo(new RepairPadNumbers(25, 0, 100, 0)));
			Assert.That(RepairPadNumbers.TryParse("999999,999999,999999,999999", out var high), Is.True);
			Assert.That(high, Is.EqualTo(new RepairPadNumbers(20000, 2000, 30000, 6000)));
		}

		[TestCase(null)]
		[TestCase("")]
		[TestCase("1,2,3")]
		[TestCase("1,2,3,4,5")]
		[TestCase("1,2,x,4")]
		[TestCase("1,2,3,99999999999")]
		public void AnUnreadableOrderChangesNothing(string text)
		{
			Assert.That(RepairPadNumbers.TryParse(text, out _), Is.False);
		}

		[Test]
		public void PlayersHaveTheDefaultsAndOnlyABotCanChangeItsOwn()
		{
			Assert.That(RepairPadNumbers.Defaults, Is.EqualTo(new RepairPadNumbers(1500, 40, 2400, 600)));
			Assert.That(RepairPadNumbers.Defaults.Clamped(), Is.EqualTo(RepairPadNumbers.Defaults));
			Assert.That(RepoFile(Numbers), Does.Contain("|| !self.Owner.IsBot ||"));
		}

		[Test]
		public void NewNumbersCountFromTheNextChangeOfTheHolder()
		{
			var service = RepoFile(Service);
			var watch = Section(service, "void WatchHolder(", "static bool MayLosePad(");
			Assert.That(watch, Does.Contain("pad.Numbers.PadLimit"));
			Assert.That(watch, Does.Not.Contain("NumbersOf("), "the holder keeps the numbers it was promoted with");

			var decide = Section(service, "void Decide(", "int EtaOf(");
			Assert.That(decide, Does.Contain("pad.Numbers = NumbersOf(pad.Owner);\n\t\t\t\tledger.Promote("));
			Assert.That(decide, Does.Contain("else if (ledger.Rebalance(tick, pad.Numbers.MaxWait, pad.Numbers.Margin, EtaOf))\n\t\t\t{\n\t\t\t\tpad.Numbers = NumbersOf("));
		}

		// ---- who queues

		[Test]
		public void TheOwnerOfTheDepotDecidesForEveryVisitor()
		{
			Assert.That(RepoFile(Service),
				Does.Contain("public bool UsesQueue(Actor host) => IsDepot(host) && !(host.Owner.IsBot && info.NativeOwnerBotTypes.Contains(host.Owner.BotType));"));
			Assert.That(RepoFile("mods/cameo/rules/world.yaml"), Does.Contain("\n\tRepairPadService:\n\t\tNativeOwnerBotTypes: classic\n"));
			Assert.That(RepoFile("mods/cameo/rules/player.yaml"), Does.Contain("\n\tRepairPadOwnerNumbers:\n"));
		}

		[Test]
		public void TheServiceReadsNothingThatExistsOnTheHostOnly()
		{
			var service = RepoFile(Service) + RepoFile(Waiting);
			foreach (var local in new[] { "RefineryLearn", "IBotLearnedKnobs", "BotUnitLeases", "SquadManagerBotModuleCA", "DesireHome", "LocalPlayer", "LocalRandom" })
				Assert.That(service, Does.Not.Contain(local), local);

			Assert.That(service, Does.Contain("[VerifySync]"));
		}

		[Test]
		public void TheBotReadsTheQueueAndGivesAWaitingUnitNoMove()
		{
			var dispatch = RepoFile(Dispatch);
			foreach (var change in new[] { ".HandOver(", ".Leave(", ".CellFailed(", ".Place(" })
				Assert.That(dispatch, Does.Not.Contain(change), change);

			Assert.That(Section(dispatch, "static void LookAtPad(", "static RepairRelease Judge("), Does.Not.Contain("\"Move\""));
			Assert.That(dispatch, Does.Contain("new Order(RepairPadNumbers.OrderName, owner.PlayerActor, false) { TargetString = wanted.Encode() }"));
			Assert.That(Section(dispatch, "static void Settle(", "static bool RouteAgain("),
				Does.Contain("if (e.Exit == RepairRelease.None && !e.Lost)\n\t\t\t\t\treturn;"), "a unit that is named twice is routed again once");
		}

		// ---- the waiting unit

		[Test]
		public void AWaitingUnitShootsFromItsCell()
		{
			var waiting = RepoFile(Waiting);
			Assert.That(Section(waiting, "void TickCell(", "void StopLeg("), Does.Contain("if (self.Location == cell)\n\t\t\t{\n\t\t\t\tShootFromHere(self);"));

			var shoot = Section(waiting, "void ShootFromHere(", "static bool NeedsHelp(");
			Assert.That(shoot, Does.Contain("autoTarget.ScanForTarget(self, false,"), "only what is in range");
			Assert.That(shoot, Does.Contain("GetAttackActivity(self, AttackSource.AttackMove, target, false, false)"), "without moving or rearming");
			Assert.That(shoot, Does.Not.Contain("service."), "its place in the queue is not touched");
		}

		[TestCase(UnitStance.HoldFire, true, false)]
		[TestCase(UnitStance.HoldFire, false, false)]
		[TestCase(UnitStance.ReturnFire, true, true)]
		[TestCase(UnitStance.ReturnFire, false, true)]
		[TestCase(UnitStance.Defend, true, false)]
		[TestCase(UnitStance.Defend, false, true)]
		[TestCase(UnitStance.AttackAnything, true, false)]
		public void AStandingWaiterAnswersAnAttackerAsItsStanceSays(UnitStance stance, bool scans, bool answers)
		{
			Assert.That(RepairReturnFire.Answers(stance, scans, true, false), Is.EqualTo(answers));
			Assert.That(RepairReturnFire.Answers(stance, scans, false, false), Is.False, "on its way");
			Assert.That(RepairReturnFire.Answers(stance, scans, true, true), Is.False, "it already shoots, or its order has ended");
		}

		[Test]
		public void OnlyTheAttackerIsAnsweredAndReturnFireNeverScans()
		{
			var notice = RepoFile("OpenRA.Mods.CA/Traits/Player/RepairPadReturnFire.cs");
			Assert.That(notice, Does.Contain("var attacker = e.Attacker;"));
			Assert.That(notice, Does.Contain("waiting.ReturnFire(self, attacker);"));
			Assert.That(notice, Does.Not.Contain("FindActors"), "a bystander is never looked for");
			Assert.That(notice, Does.Not.Contain("ScanFor"));
			Assert.That(RepoFile("mods/cameo/rules/player.yaml"), Does.Contain("\n\tRepairPadReturnFire:\n"));

			var waiting = RepoFile(Waiting);
			Assert.That(Section(waiting, "void ShootFromHere(", "public void ReturnFire("), Does.Contain("autoTarget.Stance < UnitStance.Defend)\n\t\t\t\treturn;"));
			var answer = Section(waiting, "public void ReturnFire(", "static bool NeedsHelp(");
			Assert.That(answer, Does.Contain("Shoot(self, Target.FromActor(attacker));"));
			Assert.That(answer, Does.Contain("!weapon.IsReachableTarget(target, false)"), "in range, without moving");
			Assert.That(answer, Does.Not.Contain("ScanFor"));
			Assert.That(answer, Does.Not.Contain("service."));
		}

		[Test]
		public void GettingThePadInterruptsTheFire()
		{
			Assert.That(Section(RepoFile(Waiting), "bool TickPad(", "void TickCell("),
				Does.Contain("if (leg != Leg.Pad)\n\t\t\t{\n\t\t\t\tif (!arrived)\n\t\t\t\t{\n\t\t\t\t\tStopLeg(self);"));
		}

		// ---- the order on the pad

		sealed class Step : Activity
		{
			public int Runs;
			public bool Done;
			public override bool Tick(Actor self)
			{
				Runs++;
				return Done || IsCanceling;
			}
		}

		static Activity Run(Activity current)
		{
			// As ActivityUtils.RunActivity: a finished activity is followed by the next one in the same tick.
			while (current != null)
			{
				var before = current;
				current = current.TickOuter(null);
				if (current == before)
					break;
			}

			return current;
		}

		[Test]
		public void AJamRepeatsTheRepairAndThenRunsTheQueuedMoveOnce()
		{
			var repair = new Step();
			var move = new Step { Done = true };
			var afterMove = new Step { Done = true };
			repair.Queue(move);
			repair.Queue(afterMove);
			var current = Run(repair);
			Assert.That(current, Is.SameAs(repair));

			var wait = new Step();
			var again = new Step();
			RepairPadOrder.Repeat(null, repair, wait, again);
			Assert.That(RepairPadOrder.IsServing(current, repair), Is.False);

			current = Run(current);
			Assert.That(current, Is.SameAs(wait), "it waits again");
			Assert.That(move.Runs, Is.EqualTo(0));

			wait.Done = true;
			current = Run(current);
			Assert.That(current, Is.SameAs(again), "it is repaired");
			Assert.That(RepairPadOrder.IsServing(current, again), Is.True);
			Assert.That(move.Runs, Is.EqualTo(0));

			again.Done = true;
			Assert.That(Run(current), Is.Null);
			Assert.That(move.Runs, Is.EqualTo(1));
			Assert.That(afterMove.Runs, Is.EqualTo(1));
		}

		[Test]
		public void AJamWithoutLaterOrdersEndsWithTheRepair()
		{
			var repair = new Step();
			Run(repair);
			var wait = new Step { Done = true };
			var again = new Step { Done = true };
			RepairPadOrder.Repeat(null, repair, wait, again);
			Assert.That(Run(repair), Is.Null);
			Assert.That(again.Runs, Is.EqualTo(1));
		}

		[Test]
		public void AStoppedOrReplacedRepairIsNoLongerServed()
		{
			var repair = new Step();
			Run(repair);
			Assert.That(RepairPadOrder.IsServing(repair, repair), Is.True);
			Assert.That(RepairPadOrder.IsServing(new Step(), repair), Is.False, "another order runs, also when it is a repair");
			Assert.That(RepairPadOrder.IsServing(null, repair), Is.False);
			Assert.That(RepairPadOrder.IsServing(null, null), Is.False);

			repair.Cancel(null);
			Assert.That(RepairPadOrder.IsServing(repair, repair), Is.False, "stopped, and still in its last ticks on the pad");
		}

		[Test]
		public void ACapturedDepotEndsItsRepairAndTheQueuedMoveGoesOn()
		{
			var repair = new Step();
			var move = new Step { Done = true };
			repair.Queue(move);
			Run(repair);
			repair.Cancel(null, true);
			Assert.That(Run(repair), Is.Null);
			Assert.That(move.Runs, Is.EqualTo(1));

			var service = RepoFile(Service);
			Assert.That(Section(service, "void Close(", "void RemovePad("), Does.Contain("CancelResupply(visit);"));
			Assert.That(Section(service, "static void CancelResupply(", "void Decide("),
				Does.Contain("RepairPadOrder.IsServing(unit.CurrentActivity, visit.Resupply))\n\t\t\t\tvisit.Resupply.Cancel(unit, true);"));
			Assert.That(Section(service, "public void HandOver(", "public void CellFailed("),
				Does.Contain("visit.Resupply = activity.NextActivity as Resupply;"), "the exact order behind the waiting step");
		}

		// ---- the checksum

		[Test]
		public void TwoUnitsThatSwapTheirCellsChangeTheChecksum()
		{
			var apart = RepairPadChecksum.Of([1, 7, 100]) + RepairPadChecksum.Of([2, 7, 200]);
			var swapped = RepairPadChecksum.Of([1, 7, 200]) + RepairPadChecksum.Of([2, 7, 100]);
			Assert.That(swapped, Is.Not.EqualTo(apart));
			Assert.That(RepairPadChecksum.Of([1, 7, 100]) + RepairPadChecksum.Of([2, 7, 200]), Is.EqualTo(apart));
			Assert.That(RepairPadChecksum.Of([0]), Is.Not.EqualTo(RepairPadChecksum.Of([0, 0])));
		}

		[Test]
		public void TheOrderOfJoiningIsPartOfTheTicket()
		{
			var ledger = Queue(2);
			Assert.That(ledger.EntryOf(1).Sequence, Is.LessThan(ledger.EntryOf(2).Sequence));
			ledger.Remove(1);
			ledger.Enqueue(1, 0, 1);
			Assert.That(ledger.EntryOf(1).Sequence, Is.GreaterThan(ledger.EntryOf(2).Sequence));
			Assert.That(ledger.EntryOf(9), Is.Null);
		}

		[Test]
		public void SuspensionsHaveTheirOwnSumAndLeaveNothingBehind()
		{
			var ledger = Queue(2);
			Assert.That(ledger.CooldownChecksum, Is.EqualTo(0));
			ledger.Suspend(1, 100);
			ledger.Suspend(2, 200);
			var both = ledger.CooldownChecksum;

			var other = Queue(2);
			other.Suspend(1, 200);
			other.Suspend(2, 100);
			Assert.That(other.CooldownChecksum, Is.Not.EqualTo(both), "as many, but with other times");
			other.Suspend(1, 100);
			other.Suspend(2, 200);
			Assert.That(other.CooldownChecksum, Is.EqualTo(both), "the way there does not matter");

			ledger.ExpireCooldowns(200);
			Assert.That(ledger.CooldownChecksum, Is.EqualTo(0));
			other.Drain();
			Assert.That(other.CooldownChecksum, Is.EqualTo(0));
		}

		[Test]
		public void TheChecksumCoversTheTicketWithoutWalkingTheQueue()
		{
			var service = RepoFile(Service);
			var sign = Section(service, "void Sign(", "static int ChecksumOf(");
			foreach (var part in new[] { "visit.Generation", "visit.Cell?.Bits", "visit.ProgressTick", "visit.NextTry", "entry?.Sequence", "entry?.EnqueuedTick", "entry?.PromotedTick", "entry?.ProgressTick" })
				Assert.That(sign, Does.Contain(part), part);

			Assert.That(sign, Does.Not.Contain("foreach"));
			Assert.That(Section(service, "void End(", "void Close("), Does.Contain("visitChecksum = unchecked(visitChecksum - visit.Checksum);"));
		}

		[Test]
		public void OnlyDepotsInUseAreKept()
		{
			Assert.That(Section(RepoFile(Service), "void ITick.Tick(", "void WatchHolder("),
				Does.Contain("if (pad.Ledger.Count == 0 && !pad.Ledger.HasCooldowns)"));
		}

		[Test]
		public void OnlyVehicleDepotsHaveAQueue()
		{
			Assert.That(RepoFile(Service), Does.Contain("depots = BaseBuilderBotModuleCA.RepairDepotsAtLoad(world.Map.Rules);"));
			Assert.That(BuildingStartLedger.IsDepot(false, true, false, false, false), Is.False, "a hospital: it repairs, but no ground vehicle uses it");
			Assert.That(BuildingStartLedger.IsDepot(true, true, true, false, false), Is.True, "a repair pad");
		}

		[Test]
		public void ThePadIsHandedOverOnlyWhenTheUnitStandsOnIt()
		{
			var pad = Section(RepoFile(Waiting), "bool TickPad(", "void TickCell(");
			Assert.That(pad, Does.Contain("if (RepairPadService.OnPad(self, host))\n\t\t\t{\n"));
			Assert.That(pad.IndexOf("service.HandOver(self, this);", StringComparison.Ordinal),
				Is.InRange(1, pad.IndexOf("return true;", StringComparison.Ordinal)));
		}

		[Test]
		public void APlayersUnitKeepsAPadThatNobodyElseWaitsFor()
		{
			Assert.That(RepoFile(Service), Does.Contain("static bool MayLosePad(Pad pad, Actor unit) => unit.Owner.IsBot || pad.Ledger.Count > 1;"));
		}
	}
}
