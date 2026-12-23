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
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Activities;
using OpenRA.Mods.CA.Activities;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	// REPAIR-QUEUE-HUMAN-01 (P2): a repair depot as the rally point of a vehicle factory.
	[TestFixture]
	public class RepairRallyTest
	{
		const string Rally = "OpenRA.Mods.CA/Traits/RepairRally.cs";
		const string Gather = "OpenRA.Mods.CA/Activities/GatherAtRepairDepot.cs";
		const string Service = "OpenRA.Mods.CA/Traits/World/RepairPadService.cs";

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

		[TestCase("SetRallyPoint", true)]
		[TestCase("Stop", true)]
		[TestCase("SetRepairRally", false)]
		[TestCase("Sell", false)]
		[TestCase(null, false)]
		public void APlainRallyPointAndStopEndTheDepotRally(string order, bool clears)
		{
			Assert.That(RepairRallyRule.Clears(order), Is.EqualTo(clears));
		}

		[TestCase(1, 1)]
		[TestCase(3, 3)]
		[TestCase(4, 3)]
		public void NewUnitsLeaveTheRingsNextToTheDepotToTheWaitingOnes(int width, int height)
		{
			var depot = new RepairRect(50, 50, 50 + width - 1, 50 + height - 1);
			for (var number = 0; number < RepairWaitSpot.Count / 2; number++)
			{
				var (x, y) = RepairWaitSpot.CellAt(depot, 0, 0, number);
				Assert.That(depot.Gap(x, y) >= 6, Is.EqualTo(number >= RepairRallyRule.FirstSpot), $"place {number}");
			}
		}

		[Test]
		public void AUnitStopsTryingAfterAFixedNumberOfTakenCells()
		{
			Assert.That(RepairRallyRule.MayTry(0), Is.True);
			Assert.That(RepairRallyRule.MayTry(RepairRallyRule.MaxTries), Is.False);
		}

		// ---- the last leg, with the real order of events (RepairGatherLeg) and without a world

		Settings settingsBefore;

		// Ticking a child activity reads the debug settings. The file does not exist, so these are the defaults.
		[SetUp]
		public void UseDefaultSettings()
		{
			settingsBefore = Game.Settings;
			Game.Settings = new Settings(Path.Combine(Path.GetTempPath(), "cameo-repair-rally-test-no-such-settings.yaml"), Arguments.Empty);
		}

		[TearDown]
		public void RestoreSettings()
		{
			Game.Settings = settingsBefore;
		}

		// One activity that ends at once and writes down that it ran.
		sealed class Mark : Activity
		{
			readonly List<string> log;
			readonly string name;

			public Mark(List<string> log, string name)
			{
				this.log = log;
				this.name = name;
			}

			public override bool Tick(Actor self)
			{
				log.Add(name);
				return true;
			}
		}

		// A move or a fight. When it is cancelled it needs one more tick, as a move that finishes its step.
		sealed class Travel : Activity
		{
			public int Runs;
			public bool Finish;
			int stepsAfterCancel = 1;

			public override bool Tick(Actor self)
			{
				Runs++;
				return IsCanceling ? stepsAfterCancel-- <= 0 : Finish;
			}
		}

		// Ticks its child itself, as AttackMoveActivity does with its move and its attack.
		sealed class Outer : Activity
		{
			public Outer(Activity child)
			{
				ChildHasPriority = false;
				QueueChild(child);
			}

			public override bool Tick(Actor self) => TickChild(self);
		}

		sealed class Leg : RepairGatherLeg
		{
			public readonly List<string> Log = new();
			public readonly List<Travel> Travels = new();
			public bool Holds = true;
			public bool HasCell = true;
			public int SearchTicks;
			public bool TravelEnds = true;
			public bool Fights;
			public int ArrivesOnTry;
			public bool Needs;
			public int NeedChecks;
			CPos at = new(-1, -1);

			public Leg()
			{
				Queue(new Mark(Log, "move"));
			}

			protected override bool DepotHolds(Actor self) => Holds;

			protected override bool FindCell(Actor self, out CPos? cell)
			{
				cell = null;
				if (SearchTicks > 0)
				{
					SearchTicks--;
					return false;
				}

				if (HasCell)
					cell = new CPos(Travels.Count, 0);

				return true;
			}

			protected override bool IsAt(Actor self, CPos cell) => at == cell;

			protected override Activity Approach(Actor self, CPos cell)
			{
				var travel = new Travel { Finish = TravelEnds };
				Travels.Add(travel);
				if (Travels.Count == ArrivesOnTry)
					at = cell;

				return Fights ? new Outer(new Outer(travel)) : new Outer(travel);
			}

			protected override bool NeedsService(Actor self)
			{
				NeedChecks++;
				return Needs;
			}

			protected override (Activity Wait, Activity Repair) Service(Actor self) => (new Mark(Log, "wait"), new Mark(Log, "repair"));
		}

		// As ActivityUtils.RunActivity: a finished activity is followed by the next one in the same tick.
		static Activity RunTick(Activity current)
		{
			while (current != null)
			{
				var before = current;
				current = current.TickOuter(null);
				if (current == before)
					break;
			}

			return current;
		}

		static void RunToTheEnd(Activity current)
		{
			for (var tick = 0; tick < 50 && current != null; tick++)
				current = RunTick(current);

			Assert.That(current, Is.Null, "the leg must end");
		}

		// Sale, capture and a lost alliance look the same here: the depot no longer holds.
		[TestCase(false)]
		[TestCase(true)]
		public void LosingTheDepotStopsARunningApproachAndKeepsTheLaterMove(bool fights)
		{
			var leg = new Leg { TravelEnds = false, Fights = fights, ArrivesOnTry = 1, Needs = true };
			Assert.That(RunTick(leg), Is.SameAs(leg));
			Assert.That(RunTick(leg), Is.SameAs(leg));
			var travel = leg.Travels[0];
			Assert.That(travel.IsCanceling, Is.False);

			leg.Holds = false;
			Assert.That(RunTick(leg), Is.SameAs(leg), "the move finishes its step first");
			Assert.That(travel.IsCanceling, Is.True, "cancelled in the tick of the loss");
			Assert.That(leg.IsCanceling, Is.False, "only the approach is cancelled");
			Assert.That(leg.Log, Is.Empty);

			// The depot comes back to its first owner. The unit does not turn round.
			leg.Holds = true;
			RunToTheEnd(leg);
			Assert.That(leg.Log, Is.EqualTo(new[] { "move" }));
			Assert.That(leg.Travels.Count, Is.EqualTo(1));
			Assert.That(leg.NeedChecks, Is.EqualTo(0));
		}

		[Test]
		public void ADepotLostBeforeTheLegBeginsStartsNoApproach()
		{
			var leg = new Leg { Holds = false, Needs = true };
			RunToTheEnd(leg);
			Assert.That(leg.Travels, Is.Empty);
			Assert.That(leg.Log, Is.EqualTo(new[] { "move" }));
		}

		[Test]
		public void AStoppedUnitGetsNoService()
		{
			var leg = new Leg { TravelEnds = false, ArrivesOnTry = 1, Needs = true };
			RunTick(leg);
			leg.Cancel(null);
			RunToTheEnd(leg);
			Assert.That(leg.Log, Is.Empty, "Stop also drops the later orders");
			Assert.That(leg.NeedChecks, Is.EqualTo(0));
		}

		[Test]
		public void NoFreeCellIsNotAnArrival()
		{
			var leg = new Leg { HasCell = false, Needs = true };
			RunToTheEnd(leg);
			Assert.That(leg.Travels, Is.Empty);
			Assert.That(leg.NeedChecks, Is.EqualTo(0));
			Assert.That(leg.Log, Is.EqualTo(new[] { "move" }));
		}

		[Test]
		public void AnUnfinishedSearchGoesOnNextTick()
		{
			var leg = new Leg { SearchTicks = 3, ArrivesOnTry = 1, Needs = true };
			for (var tick = 0; tick < 3; tick++)
			{
				Assert.That(RunTick(leg), Is.SameAs(leg));
				Assert.That(leg.Travels, Is.Empty);
			}

			RunToTheEnd(leg);
			Assert.That(leg.Travels.Count, Is.EqualTo(1));
			Assert.That(leg.Log, Is.EqualTo(new[] { "wait", "repair", "move" }));
		}

		[Test]
		public void EightMissedCellsEndTheLegWithoutService()
		{
			var leg = new Leg { Needs = true };
			RunToTheEnd(leg);
			Assert.That(leg.Travels.Count, Is.EqualTo(RepairRallyRule.MaxTries));
			Assert.That(leg.NeedChecks, Is.EqualTo(0));
			Assert.That(leg.Log, Is.EqualTo(new[] { "move" }));
		}

		[TestCase(1)]
		[TestCase(8)]
		public void AnArrivedUnitQueuesForServiceBeforeTheOrdersItWasGivenOnTheWay(int arrivesOnTry)
		{
			var leg = new Leg { ArrivesOnTry = arrivesOnTry, Needs = true };
			RunToTheEnd(leg);
			Assert.That(leg.Travels.Count, Is.EqualTo(arrivesOnTry));
			Assert.That(leg.Log, Is.EqualTo(new[] { "wait", "repair", "move" }));
		}

		// Undamaged and full when it left the factory: only what it needs on arrival counts, for example ammo it used on the way.
		[TestCase(true)]
		[TestCase(false)]
		public void TheNeedIsReadOnceOnArrival(bool needsAmmoOnArrival)
		{
			var leg = new Leg { TravelEnds = false, ArrivesOnTry = 1 };
			RunTick(leg);
			Assert.That(leg.NeedChecks, Is.EqualTo(0));

			leg.Needs = needsAmmoOnArrival;
			leg.Travels[0].Finish = true;
			RunToTheEnd(leg);
			Assert.That(leg.NeedChecks, Is.EqualTo(1));
			Assert.That(leg.Log, Is.EqualTo(needsAmmoOnArrival ? new[] { "wait", "repair", "move" } : new[] { "move" }));
		}

		[Test]
		public void TheLegAsksTheDepotAndTheServiceOfTheUnit()
		{
			var gather = RepoFile(Gather);
			Assert.That(gather, Does.Contain("DepotHolds(Actor self) => depot.Type == TargetType.Actor && depot.Actor.Owner.IsAlliedWith(self.Owner);"));
			Assert.That(gather, Does.Contain("IsAt(Actor self, CPos cell) => self.Location == cell;"));
			Assert.That(gather, Does.Contain("NeedsService(Actor self) => service.CanServe(self, depot.Actor);"));
			Assert.That(gather, Does.Contain("(new WaitForRepairPad(self, depot.Actor, service), new Resupply("));
			Assert.That(gather, Does.Not.Contain("service.Join("), "a healthy unit takes no place in the queue");
			Assert.That(Section(RepoFile(Service), "public CPos? FindGatherCell(", "int EtaOf("), Does.Contain("gatherChecks, ref number"), "its own budget");
		}

		[Test]
		public void TheDepotIsKeptAsATargetAndIsPartOfTheChecksum()
		{
			var rally = RepoFile(Rally);
			Assert.That(rally, Does.Contain("[VerifySync]\n\t\tTarget depot = Target.Invalid;"));
			Assert.That(rally, Does.Contain("service.IsDepot(target.Actor) && target.Actor.Owner.IsAlliedWith(self.Owner);"));

			var resolve = Section(rally, "void IResolveOrder.ResolveOrder(", "void INotifyOwnerChanged.OnOwnerChanged(");
			Assert.That(resolve, Does.Contain("|| !IsRallyDepot(self, order.Target))\n\t\t\t\treturn;"), "checked again when the order arrives");
			Assert.That(resolve, Does.Contain("if (!order.Queued)\n\t\t\t\trallyPoint.Path.Clear();"), "Shift keeps the points before it");
			Assert.That(Section(rally, "void INotifyOwnerChanged.OnOwnerChanged(", "void INotifyProduction.UnitProduced("), Does.Contain("depot = Target.Invalid;"));
		}

		[Test]
		public void VehicleFactoriesHaveTheOrder()
		{
			var factory = Section(RepoFile("mods/cameo/rules/defaults.yaml"), "\n^IsWeaponFactory:\n", "\n^IsVehicleDropzone:\n");
			Assert.That(factory, Does.Contain("\n\tRepairRally:\n"));
		}
	}
}
