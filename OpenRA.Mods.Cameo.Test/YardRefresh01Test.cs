#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Planner = OpenRA.Mods.Cameo.Traits.BotModules.ExpansionPlannerBotModule;
using Policy = OpenRA.Mods.Cameo.Traits.BotModules.ExpansionPlannerBotModule.ExpandFixPolicy;

namespace OpenRA.Mods.Cameo.Test
{
	// YARD-REFRESH-01 (CRASH_ROOT_01 G1-G3, ChatGPT S2 triage). The own-yard list and the ExpandContext generation follow the yard events at once.
	// The replay below drives the pure YardView plus a model of the ExpandContext cache key (tick, snapshot serial, list identity); it cannot construct the
	// planner trait (no world harness in this project), so the source pins tie the model to the real code.
	[TestFixture]
	public sealed class YardRefresh01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fix() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpandFix.cs");

		// The cache of ExpandContext(): one context per (tick, serial), also dropped when the list object it was built from is no longer the planner's list.
		sealed class ContextModel
		{
			List<CPos> builtFrom;
			int builtTick = int.MinValue;
			int builtSerial = -1;
			public IReadOnlyList<CPos> Anchors;
			public int Builds;

			public IReadOnlyList<CPos> Get(int tick, int serial, List<CPos> ownYardCells)
			{
				if (!ReferenceEquals(builtFrom, ownYardCells))
					builtTick = int.MinValue;

				if (builtTick == tick && builtSerial == serial)
					return Anchors;

				builtTick = tick;
				builtSerial = serial;
				builtFrom = ownYardCells;
				Builds++;
				return Anchors = ownYardCells;
			}

			// What RefreshOwnYards does to the cache: tick reset (the serial bump comes from the caller).
			public void Drop() => builtTick = int.MinValue;
		}

		[Test]
		public void YardLostThenCachedEmptyListThenReplacementYardNeverThrowsAndAnchorsFollowAtOnce()
		{
			// The crash game (CRASH_ROOT_01): yard lost at about t10150, bot has no yard, a gate call caches the empty list, the second MCV deploys at t10649, the next gate call reads anchors.
			var view = new Planner.YardView();
			var model = new ContextModel();
			var serial = 0;
			view.Refresh([(1100u, new CPos(10, 10))]);
			serial++;
			Assert.That(model.Get(10000, serial, view.Cells), Has.Count.EqualTo(1));

			// Lost: the remove event rebuilds the list (empty) and bumps the generation.
			view.Refresh([]);
			serial++;
			model.Drop();
			var cachedEmpty = model.Get(10151, serial, view.Cells);
			Assert.That(cachedEmpty, Is.Empty);

			// The gate on an empty list answers "no anchor" instead of throwing (the old anchors.Min threw here).
			Assert.That(Policy.NearestDistance(new CPos(40, 40), cachedEmpty), Is.EqualTo(-1));
			Assert.That(Policy.NearestDistance(new CPos(40, 40), view.Cells), Is.EqualTo(-1));

			// Replacement yard deploys in the SAME tick the cache was filled: the add event refreshes before any later gate call.
			var generation = view.Generation;
			view.Refresh([(1166u, new CPos(20, 20))]);
			serial++;
			model.Drop();
			Assert.That(view.Generation, Is.EqualTo(generation + 1));
			var rebuilt = model.Get(10151, serial, view.Cells);
			Assert.That(rebuilt, Is.EqualTo(new List<CPos> { new CPos(20, 20) }), "anchors are the replacement yard at once, not after the next 250-tick replan");
			Assert.That(rebuilt, Is.Not.SameAs(cachedEmpty));
			Assert.That(() => Policy.NearestDistance(new CPos(40, 20), rebuilt), Throws.Nothing);
			Assert.That(Policy.NearestDistance(new CPos(40, 20), rebuilt), Is.EqualTo(20));
		}

		[Test]
		public void TheStaleCachedListIsTheOldCrashShape()
		{
			// Without the refresh the cached context keeps the old (empty) list while the planner's list is non-empty; Min over it is the exception of the crash.
			var cached = new List<CPos>();
			Assert.Throws<InvalidOperationException>(() => cached.Min(y => (y - new CPos(40, 40)).Length));
		}

		[Test]
		public void EveryChangeBuildsANewListObjectAndBumpsTheGeneration()
		{
			var view = new Planner.YardView();
			var g0 = view.Generation;
			var first = view.Cells;
			view.Refresh([(5u, new CPos(1, 1))]);
			var second = view.Cells;
			view.Refresh([(5u, new CPos(1, 1))]);
			Assert.That(view.Generation, Is.EqualTo(g0 + 2));
			Assert.That(second, Is.Not.SameAs(first));
			Assert.That(view.Cells, Is.Not.SameAs(second), "even an unchanged set is a new object, so a cache keyed on identity always drops");
		}

		[Test]
		public void CapturedYardIsARemovalThenAnAddAndTheCellsStayInActorIdOrder()
		{
			// Capture: ActorRemoved (old owner) then ActorAdded (new owner). For the loser the yard leaves; for the captor it appears. Cells follow the id order of the replan walk.
			var loser = new Planner.YardView();
			loser.Refresh([(7u, new CPos(30, 30)), (3u, new CPos(5, 5))]);
			Assert.That(loser.Cells, Is.EqualTo(new List<CPos> { new CPos(5, 5), new CPos(30, 30) }), "ordered by actor id, like the walk");

			loser.Refresh([(3u, new CPos(5, 5))]);
			Assert.That(loser.Cells, Is.EqualTo(new List<CPos> { new CPos(5, 5) }));

			var captor = new Planner.YardView();
			captor.Refresh([(2u, new CPos(1, 1)), (7u, new CPos(30, 30))]);
			Assert.That(captor.Cells, Does.Contain(new CPos(30, 30)));
		}

		[Test]
		public void TheEventsRefreshTheListThroughTheSnapshotWithoutReadingATypeAndOnlyWithTheRowOn()
		{
			var fix = Fix();
			Assert.That(fix, Does.Contain("bool YardRefreshOn => Info.YardRefresh && !ablateYardRefresh.Off(player, AblationIds.YardRefresh);"));
			Assert.That(fix, Does.Contain("info.CrawlAllyAnchor || info.YardRefresh))"), "the asset index hook is armed by this switch too");

			var add = fix.Substring(fix.IndexOf("void AssetAdded(Actor a)", StringComparison.Ordinal));
			add = add.Substring(0, add.IndexOf("void AssetRemoved(Actor a)", StringComparison.Ordinal));
			Assert.That(add, Does.Contain("if (a.Owner == player && YardRefreshOn && snapshot.OwnYards.Contains(a))\n\t\t\t\tRefreshOwnYards();"));
			Assert.That(add.IndexOf("Classify(a, snapshot);", StringComparison.Ordinal), Is.LessThan(add.IndexOf("RefreshOwnYards();", StringComparison.Ordinal)), "the new yard is classified before the list is rebuilt");

			var remove = fix.Substring(fix.IndexOf("void AssetRemoved(Actor a)", StringComparison.Ordinal));
			remove = remove.Substring(0, remove.IndexOf("void RefreshOwnYards()", StringComparison.Ordinal));
			var read = remove.IndexOf("var wasOwnYard = YardRefreshOn && snapshot.OwnYards.Contains(a);", StringComparison.Ordinal);
			var forget = remove.IndexOf("snapshot.Forget(a);", StringComparison.Ordinal);
			var refresh = remove.IndexOf("RefreshOwnYards();", StringComparison.Ordinal);
			Assert.That(read, Is.GreaterThan(0));
			Assert.That(forget, Is.GreaterThan(read), "membership is read before the Forget");
			Assert.That(refresh, Is.GreaterThan(forget), "the list is rebuilt after the yard left the snapshot");
			Assert.That(add + remove, Does.Not.Contain(".Info"), "neither event reads an actor type itself");
		}

		[Test]
		public void TheRefreshReplacesTheListBumpsTheSerialAndDropsTheCachedContext()
		{
			var fix = Fix();
			var start = fix.IndexOf("void RefreshOwnYards()", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0));
			var body = fix.Substring(start, 900);
			Assert.That(body, Does.Contain("if (!y.IsDead && y.IsInWorld && y.Owner == player)"));
			Assert.That(body, Does.Contain("yardView.Refresh(live);"));
			Assert.That(body, Does.Contain("ownYardCells = yardView.Cells;"));
			Assert.That(body, Does.Contain("snapshotSerial++;"));
			Assert.That(body, Does.Contain("expandContextTick = int.MinValue;"));
		}

		// Y2a: a minimal model of the snapshot pass (AccessSnapshot + StepSnapshot paging + the add and remove handlers), driven by ids. The source pins below tie it to the code.
		sealed class PassModel
		{
			public const int Page = 2;
			public sealed record A(uint Id, int Owner, bool Yard);
			readonly SortedDictionary<uint, A> index = new();
			public HashSet<uint> Snapshot = new();
			HashSet<uint> building;
			uint from;
			public bool PassFix = true;
			public readonly Planner.YardView View = new();
			const int Me = 1;

			void Classify(A a, HashSet<uint> into) { if (a.Owner == Me && a.Yard) into.Add(a.Id); }

			public void Seed(params A[] all) { foreach (var a in all) { index[a.Id] = a; Classify(a, Snapshot); } Refresh(); }

			public void Add(A a)
			{
				index[a.Id] = a;
				Classify(a, Snapshot);
				if (PassFix && building != null && a.Id < from)
					Classify(a, building);
				if (a.Owner == Me && Snapshot.Contains(a.Id))
					Refresh();
			}

			public void Remove(uint id)
			{
				if (!index.Remove(id))
					return;
				var was = Snapshot.Contains(id);
				Snapshot.Remove(id);
				building?.Remove(id);
				if (was)
					Refresh();
			}

			public void Step()
			{
				if (building == null) { building = new HashSet<uint>(); from = 0; }
				var page = index.Where(kv => kv.Key >= from).Take(Page).ToList();
				foreach (var kv in page) { Classify(kv.Value, building); from = kv.Key + 1; }
				if (page.Count < Page) { Snapshot = building; building = null; }
			}

			void Refresh() => View.Refresh(Snapshot.Select(i => (i, new CPos((int)i, 0))));
			public List<uint> Yards => View.Cells.Select(c => (uint)c.X).ToList();
		}

		[Test]
		public void CaptureInAfterTheCursorSurvivesTheSwapAndALaterYardEvent()
		{
			foreach (var fix in new[] { true, false })
			{
				var m = new PassModel { PassFix = fix };
				m.Seed(new PassModel.A(1, 1, true), new PassModel.A(2, 2, false), new PassModel.A(3, 1, false), new PassModel.A(4, 1, false), new PassModel.A(5, 1, false));
				m.Step();
				m.Step();
				// The cursor is past id 2 (it paged ids 1-4). Actor 2 is captured: removed from its owner, added to ours with the same id.
				m.Remove(2);
				m.Add(new PassModel.A(2, 1, true));
				m.Step();
				Assert.That(m.Yards, Is.EquivalentTo(new uint[] { 1, 2 }));
				// The pass swapped in; a later own yard event rebuilds the list from the new snapshot.
				m.Add(new PassModel.A(9, 1, true));
				if (fix)
					Assert.That(m.Yards, Is.EquivalentTo(new uint[] { 1, 2, 9 }), "the captured yard is still listed after the swap");
				else
					Assert.That(m.Yards, Is.Not.EquivalentTo(new uint[] { 1, 2, 9 }), "without the fix the captured yard is dropped at the swap (the Y1 shape)");
			}
		}

		[Test]
		public void LossRedeployCaptureOutAndTransformFollowTheEvents()
		{
			var m = new PassModel();
			m.Seed(new PassModel.A(1, 1, true), new PassModel.A(2, 1, true));
			m.Remove(1);
			Assert.That(m.Yards, Is.EquivalentTo(new uint[] { 2 }));
			m.Remove(2);
			Assert.That(m.Yards, Is.Empty, "last yard lost");
			m.Add(new PassModel.A(7, 1, true));
			Assert.That(m.Yards, Is.EquivalentTo(new uint[] { 7 }), "redeploy");
			m.Remove(7);
			m.Add(new PassModel.A(7, 3, true));
			Assert.That(m.Yards, Is.Empty, "captured out");
			m.Remove(8);
			m.Add(new PassModel.A(8, 1, true));
			Assert.That(m.Yards, Is.EquivalentTo(new uint[] { 8 }), "undeploy to MCV then deploy: remove then add");
		}

		[Test]
		public void ThePassIsTiedToTheSourceByPins()
		{
			var fix = Fix();
			Assert.That(fix, Does.Contain("if (building != null && a.ActorID < buildFrom && YardRefreshOn)\n\t\t\t\tClassify(a, building);"));
			Assert.That(fix, Does.Contain("var n = assetIndex.Page(buildFrom, SnapshotPageEntries, snapshotPage);"));
			Assert.That(fix, Does.Contain("buildFrom = id + 1;"));
			Assert.That(fix, Does.Contain("building?.Forget(a);"));
			Assert.That(fix, Does.Contain("void CheckYardRefresh(List<CPos> walk)"));
			Assert.That(fix, Does.Contain("yard_refresh_mismatch"));
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs"), Does.Contain("CheckYardRefresh(yardCells);\n\t\t\townYardCells = yardCells;"));
		}

		[Test]
		public void TheSwitchIsOffInCodeArmedInYamlAndHasItsOwnAblationRow()
		{
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs"), Does.Contain("public readonly bool YardRefresh = false;"));
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tYardRefresh: true"));
			Assert.That(Source("mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.YardRefresh01.cs"), Does.Contain("\"yard_refresh\""));
		}
	}
}
