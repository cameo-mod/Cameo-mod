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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	// REPAIR-QUEUE-HUMAN-01 (P3): the display of the repair queue.
	[TestFixture]
	public class RepairQueueDisplayTest
	{
		const string Display = "OpenRA.Mods.CA/Traits/World/RepairQueueDisplay.cs";
		const string Panel = "OpenRA.Mods.CA/Widgets/Logic/Ingame/RepairQueuePanelLogic.cs";
		const string Rows = "OpenRA.Mods.CA/Widgets/RepairQueueRowsWidget.cs";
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

		// ---- the order shown is the order of the queue

		// Unit 1 is far and joined first, 2 and 3 are equally near, 4 is nearest.
		static int Eta(RepairQueueEntry e) => e.UnitId switch { 1 => 900, 2 => 300, 3 => 300, _ => 100 };

		static RepairDepotLedger Queue()
		{
			var ledger = new RepairDepotLedger(9, false);
			for (uint id = 1; id <= 4; id++)
				Assert.That(ledger.Enqueue(id, 10, 1), Is.True);

			return ledger;
		}

		static uint[] Order(RepairDepotLedger ledger, int tick, int maxWait) => ledger.InOrder(tick, maxWait, Eta).Select(e => e.UnitId).ToArray();

		[Test]
		public void TheNearestIsShownFirstAndTiesKeepTheOrderOfJoining()
		{
			Assert.That(Order(Queue(), 20, 1000), Is.EqualTo(new uint[] { 4, 2, 3, 1 }));
		}

		[Test]
		public void TheHolderIsShownFirstAndASuspendedUnitLast()
		{
			var ledger = Queue();
			Assert.That(ledger.Promote(20, 1000, Eta).UnitId, Is.EqualTo(4));
			ledger.Suspend(4, 500);
			Assert.That(ledger.Promote(21, 1000, Eta).UnitId, Is.EqualTo(2));
			Assert.That(Order(ledger, 21, 1000), Is.EqualTo(new uint[] { 2, 3, 1, 4 }));
		}

		[TestCase(20)]
		[TestCase(5000)]
		public void UnitsGetThePadInTheOrderShown(int tick)
		{
			var ledger = Queue();
			var shown = Order(ledger, tick, 1000);
			foreach (var id in shown)
			{
				Assert.That(ledger.Promote(tick, 1000, Eta).UnitId, Is.EqualTo(id));
				ledger.Remove(id);
			}
		}

		// The label of a single selected unit counts its place instead of sorting the queue.
		[TestCase(20, false)]
		[TestCase(20, true)]
		[TestCase(5000, true)]
		public void ACountedPlaceIsThePlaceInTheOrder(int tick, bool suspended)
		{
			var ledger = Queue();
			ledger.Promote(20, 1000, Eta);
			if (suspended)
				ledger.Suspend(2, 9000);

			var order = Order(ledger, tick, 1000);
			for (var i = 0; i < order.Length; i++)
				Assert.That(ledger.PlaceOf(order[i], tick, 1000, Eta), Is.EqualTo(i + 1));

			Assert.That(ledger.PlaceOf(77, tick, 1000, Eta), Is.EqualTo(0), "not in the queue");
		}

		[Test]
		public void LookingChangesNothing()
		{
			var ledger = Queue();
			ledger.Promote(20, 1000, Eta);
			var before = ledger.Entries.Select(e => (e.UnitId, e.Slot, e.EnqueuedTick, e.PromotedTick, e.ProgressTick)).ToArray();
			ledger.InOrder(5000, 10, Eta).Clear();
			ledger.PlaceOf(1, 5000, 10, Eta);
			Assert.That(ledger.Entries.Select(e => (e.UnitId, e.Slot, e.EnqueuedTick, e.PromotedTick, e.ProgressTick)).ToArray(), Is.EqualTo(before));
			Assert.That(ledger.Active.UnitId, Is.EqualTo(4));
		}

		// ---- what is said about a unit

		[TestCase(true, true, true, true, true, false, false, RepairQueueState.Repairing)]
		[TestCase(true, true, true, true, false, false, false, RepairQueueState.NoFunds)]
		[TestCase(true, true, true, false, false, false, false, RepairQueueState.DepotOff)]
		[TestCase(true, true, false, false, false, false, false, RepairQueueState.Rearming)]
		[TestCase(true, false, true, true, true, false, false, RepairQueueState.ToPad)]
		[TestCase(true, false, true, true, true, true, false, RepairQueueState.Blocked)]
		[TestCase(false, false, true, true, true, true, true, RepairQueueState.Blocked)]
		[TestCase(false, false, true, true, true, false, true, RepairQueueState.Waiting)]
		[TestCase(false, false, true, true, false, false, false, RepairQueueState.Approaching)]
		public void AUnitHasOneState(bool holder, bool onPad, bool damaged, bool works, bool funds, bool blocked, bool standing, RepairQueueState state)
		{
			Assert.That(RepairQueueShow.StateOf(holder, onPad, damaged, works, funds, blocked, standing), Is.EqualTo(state));
		}

		[Test]
		public void AWorsePlaceIsExplainedForAWhile()
		{
			Assert.That(RepairQueueShow.MovedBackUntil(0, 3, 0, 100), Is.EqualTo(0), "new in the picture");
			var until = RepairQueueShow.MovedBackUntil(2, 3, 0, 100);
			Assert.That(until, Is.EqualTo(100 + RepairQueueShow.MovedBackTicks));
			Assert.That(RepairQueueShow.MovedBackUntil(3, 3, until, 110), Is.EqualTo(until));
			Assert.That(RepairQueueShow.MovedBackUntil(3, 2, until, 120), Is.EqualTo(0), "better again");
		}

		[TestCase(10, 1000, 20, 400, 5)]
		[TestCase(10, 10, 20, 4000, 1)]
		[TestCase(10, 0, 20, 400, 0)]
		public void ARepairStepCostsWhatTheEngineCharges(int hp, int cost, int percent, int maxHp, int expected)
		{
			Assert.That(RepairQueueShow.StepCost(hp, cost, percent, maxHp), Is.EqualTo(expected));
		}

		[Test]
		public void APictureIsKeptForTenTicks()
		{
			Assert.That(RepairQueueShow.IsOld(100, 109), Is.False);
			Assert.That(RepairQueueShow.IsOld(100, 110), Is.True);
			Assert.That(RepairQueueShow.IsOld(100, 5), Is.True, "another game");
		}

		// ---- who may know what

		[TestCase(true, false, true)]
		[TestCase(false, true, true)]
		[TestCase(false, false, false)]
		public void ADepotIsAskedOnlyByItsTeamOrWithFullVision(bool full, bool team, bool asks)
		{
			Assert.That(RepairQueueShow.MayAsk(full, team), Is.EqualTo(asks));
		}

		[TestCase(true, false, false, false, false, true, "full vision")]
		[TestCase(false, true, true, false, false, true, "an own unit")]
		[TestCase(false, false, true, false, true, true, "an ally in sight")]
		[TestCase(false, false, true, false, false, false, "a hidden ally")]
		[TestCase(false, false, false, false, true, true, "another player's unit in sight")]
		[TestCase(false, false, false, false, false, false, "another player's unit out of sight")]
		[TestCase(false, true, true, true, false, true, "the view of a defeated player: his own unit")]
		[TestCase(false, false, true, true, true, true, "the view of a defeated player: his ally in sight")]
		[TestCase(false, false, true, true, false, false, "the view of a defeated player: a hidden ally")]
		[TestCase(false, false, false, true, true, false, "the view of a defeated player: the engine calls everybody his ally")]
		public void AUnitIsKnownOnlyToWhoReallySeesIt(bool full, bool own, bool team, bool spectating, bool seen, bool known, string what)
		{
			Assert.That(RepairQueueShow.MayKnow(full, own, team, spectating, seen), Is.EqualTo(known), what);
		}

		static (string Name, string Status, string Label) Text(string status) => ("Tank", status, "Place 1: " + status);

		[Test]
		public void AUnitThatGoesOutOfSightIsMaskedBeforeTheNextPicture()
		{
			var detail = new RepairQueueDetail();
			var viewer = new object();
			Assert.That(detail.Of(true, viewer, 100, "waiting", Text)?.Status, Is.EqualTo("waiting"));

			// The same picture, as in a paused game. What was kept is gone and nothing is read.
			Assert.That(detail.Of<string>(false, viewer, 100, "waiting", _ => throw new InvalidOperationException("a hidden unit was read")), Is.Null);
			Assert.That(detail.Of(true, viewer, 100, "repairing", Text)?.Status, Is.EqualTo("repairing"), "in sight again: read anew");
		}

		[Test]
		public void AnotherViewerNeverGetsTheTextOfTheLastOne()
		{
			var detail = new RepairQueueDetail();
			var player = new object();
			Assert.That(detail.Of(true, null, 100, "repair paused", Text)?.Status, Is.EqualTo("repair paused"), "full vision");
			Assert.That(detail.Of(true, player, 100, "repairing", Text)?.Status, Is.EqualTo("repairing"), "one player's view, same picture");
			Assert.That(detail.Of(false, new object(), 100, "repairing", Text), Is.Null, "the view of an enemy");
			Assert.That(detail.Of(true, null, 100, "rearming", Text)?.Status, Is.EqualTo("rearming"), "full vision again");
		}

		[Test]
		public void ATextIsMadeOncePerPicture()
		{
			var detail = new RepairQueueDetail();
			var made = 0;
			(string, string, string) Make(int n) => ("", (++made).ToString(), "");
			for (var frame = 0; frame < 20; frame++)
				Assert.That(detail.Of(true, null, 100, frame, Make)?.Status, Is.EqualTo("1"));

			Assert.That(detail.Of(true, null, 110, 0, Make)?.Status, Is.EqualTo("2"));
		}

		[Test]
		public void TheViewerIsAskedAtEveryLookAndNotOncePerPicture()
		{
			var display = RepoFile(Display);

			// Only here is the engine's answer used, and never its rule that a spectator is everybody's ally.
			Assert.That(display, Does.Not.Contain("IsAlliedWith("));
			Assert.That(display, Does.Not.Contain("RelationshipWith("));
			Assert.That(display, Does.Contain("IsTeam(actor.Owner, viewer), viewer.Spectating, actor.CanBeViewedByPlayer(viewer));"));
			Assert.That(display, Does.Contain("world.RenderPlayer ?? (world.LocalPlayer is { Spectating: false } player ? player : null);"));

			// A picture holds the order only.
			var picture = Section(display, "public sealed class RepairQueueView", "[TraitLocation(");
			foreach (var banned in new[] { "Player", "string", "Status", "Label", "Color" })
				Assert.That(picture, Does.Not.Contain(banned));

			// The list asks for the viewer in every frame, and every text goes through RepairQueueDetail.
			Assert.That(Section(display, "public RepairQueueLine LineAt(", "public string TitleOf("), Does.Contain("var viewer = Viewer();"));
			Assert.That(display, Does.Contain("unit.Detail.Of(MayKnow(unit.Visit.Unit, viewer), viewer, unit.Tick, unit, describe);"));
			Assert.That(display.Split("Describe(").Length - 1, Is.EqualTo(1), "nobody else calls it");
			Assert.That(display.Split("StateOf(visit, ").Length - 1, Is.EqualTo(1));

			// The panel decides when it is drawn, so a change of the viewer closes it in the same frame, also while the game is paused.
			var panel = RepoFile(Panel);
			Assert.That(panel, Does.Contain("panel.IsVisible = Look;"));
			Assert.That(panel, Does.Not.Contain("void Tick("));
		}

		// ---- the list has a fixed number of row widgets

		[TestCase(0)]
		[TestCase(3)]
		[TestCase(30)]
		[TestCase(1000)]
		public void AFewRowsFillTheListAtEveryScrollPosition(int count)
		{
			const int Height = 110;
			const int Row = 18;
			var pool = RepairQueueShow.PoolSize(Height, Row);
			Assert.That(pool, Is.EqualTo(8), "the same for every queue");

			var end = Math.Max(0, count * Row - Height);
			for (var scrolled = -2; scrolled <= end; scrolled++)
			{
				var first = RepairQueueShow.FirstRow(scrolled, Row, count, pool);
				Assert.That(first, Is.GreaterThanOrEqualTo(0));
				Assert.That(first * Row, Is.LessThanOrEqualTo(Math.Max(0, scrolled)), "no gap at the top");
				Assert.That(Math.Min(count, first + pool) * Row, Is.GreaterThanOrEqualTo(Math.Min(count * Row, scrolled + Height)), "no gap at the bottom");
			}
		}

		[Test]
		public void TheListNeverMakesOrRemovesARowForAUnit()
		{
			var panel = RepoFile(Panel);
			Assert.That(panel.Split("AddChild(").Length - 1, Is.EqualTo(1));
			Assert.That(panel, Does.Contain("for (var i = 0; i < lines.Length; i++)\n\t\t\t\trows.AddChild(Row(template, i));"));
			Assert.That(panel, Does.Not.Contain("RemoveChild("));
			Assert.That(RepoFile(Rows), Does.Contain("public override void Draw() { Arrange(); }"));
		}

		// ---- display only

		[Test]
		public void TheDisplayGivesNoOrdersAndHasNoSyncedState()
		{
			foreach (var file in new[] { Display, Panel, Rows })
			{
				var text = RepoFile(file);
				foreach (var banned in new[] { "IssueOrder", "new Order(", "ISync", "VerifySync", "SharedRandom", "QueueActivity", ".Cancel(", "service.Join(", "PadFor(" })
					Assert.That(text, Does.Not.Contain(banned), file);
			}

			var asked = Section(RepoFile(Service), "public bool InUse =>", "public bool IsReserved(CPos cell)");
			Assert.That(asked, Does.Not.Contain("PadFor("), "asking never creates a queue");
			Assert.That(asked, Does.Not.Contain("Sign("));
		}

		[Test]
		public void NothingIsDoneWithoutAQueueOrOffTheScreen()
		{
			var display = RepoFile(Display);
			Assert.That(display, Does.Contain("if (!service.InUse || world.Selection.Actors.Count != 1)\n\t\t\t\treturn null;"));
			Assert.That(Section(display, "IRenderAnnotations.RenderAnnotations(", "bool IRenderAnnotations."), Does.Contain("if (service.InUse)\n"));
			Assert.That(display, Does.Contain("(alone ? Alone(visit) : InView(visit))"), "one selected unit does not put the queue in order");
			Assert.That(display, Does.Contain("if (!IsShown(wr, actor))\n\t\t\t\t\tcontinue;"));
			Assert.That(display, Does.Contain("if (views.TryGetValue(depot.ActorID, out var last) && !RepairQueueShow.IsOld(last.Tick, tick))\n\t\t\t\treturn last;"));
		}

		[Test]
		public void OnlyOwnAndAlliedDepotsAreShown()
		{
			var display = RepoFile(Display);
			Assert.That(display, Does.Contain("MayShow(Actor depot, Player viewer) => MayAsk(depot.Owner, viewer) && MayKnow(depot, viewer);"));
			Assert.That(display, Does.Contain("service.CountOf(depot) > 0 && MayShow(depot, Viewer()) ? ViewOf(depot) : null;"));
			Assert.That(display, Does.Contain("if (depot.IsDead || !MayAsk(depot.Owner, viewer) || !MayKnow(actor, viewer) || (actor.Owner != viewer && !MayKnow(depot, viewer)))\n\t\t\t\t\treturn null;"));
			Assert.That(display, Does.Contain("return service.CountOf(actor) > 0 && MayShow(actor, viewer) ? TitleOf(actor) : null;"));
			Assert.That(display, Does.Contain("var hasFunds = (viewer != null && unit.Owner != viewer) || HasFunds("), "another player's money");
		}

		[Test]
		public void TheTraitTheTextsAndThePanelAreThere()
		{
			Assert.That(RepoFile("mods/cameo/rules/world.yaml"), Does.Contain("\n\tRepairQueueDisplay:\n"));
			Assert.That(RepoFile("mods/cameo/mod.yaml"), Does.Contain("\n\tcameo|chrome/ingame_repair_queue.yaml\n"));
			Assert.That(RepoFile("mods/cameo/chrome/ingame_repair_queue.yaml"), Does.Contain("Background@REPAIR_QUEUE_PANEL:\n"));
			foreach (var file in new[] { "player", "observer" })
				Assert.That(RepoFile($"mods/cameo/chrome/ingame_{file}.yaml"), Does.Contain("\t\tContainer@REPAIR_QUEUE_ROOT:\n\t\t\tLogic: RepairQueuePanelLogic\n"));

			var texts = RepoFile("mods/cameo/fluent/en.ftl");
			foreach (var line in RepoFile(Display).Split('\n').Where(l => l.Contains("\t\tconst string ")))
			{
				var key = line.Split('"')[1];
				Assert.That(texts, Does.Contain("\n" + key + " = "));
			}
		}
	}
}
