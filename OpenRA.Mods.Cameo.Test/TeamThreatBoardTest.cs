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
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class TeamThreatBoardTest
	{
		// Regions in a line: each one's neighbours are the regions one index either side.
		static IReadOnlyList<int> Line(int i, int count)
		{
			var list = new List<int>(2);
			if (i > 0)
				list.Add(i - 1);
			if (i < count - 1)
				list.Add(i + 1);
			return list;
		}

		static ThreatFieldCore.Input Field(int[] ground, int[] air = null, int[] staleness = null,
			int alpha = 0, int decay = 7500, int spread = 0)
		{
			var n = ground.Length;
			return new ThreatFieldCore.Input
			{
				Ground = ground,
				Air = air ?? new int[n],
				Staleness = staleness ?? new int[n],
				Neighbours = i => Line(i, n),
				AlphaPercent = alpha,
				DecayTicks = decay,
				SpreadPercent = spread,
			};
		}

		static void Finish(ThreatFieldCore core)
		{
			for (var k = 0; k < 100; k++)
				if (core.Step(1))
					return;

			Assert.Fail("the cycle did not complete");
		}

		static int[] Values(TeamThreatBoard board, int count)
		{
			var values = new int[2 * count];
			for (var i = 0; i < count; i++)
			{
				values[i] = board.ThreatAt(i, false);
				values[count + i] = board.ThreatAt(i, true);
			}

			return values;
		}

		static string RepoText(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found");
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void SpreadAddsAHalfOfEachNeighbourAndKeepsOwn()
		{
			var core = new ThreatFieldCore(3);
			core.Start(Field(new[] { 0, 100, 0 }, air: new[] { 100, 0, 0 }, spread: 50));
			Finish(core);

			Assert.That(core.ThreatAt(0, false), Is.EqualTo(50), "ground: 0 + half of the 100 next to it");
			Assert.That(core.ThreatAt(1, false), Is.EqualTo(100), "ground: its own 100, neighbours are empty");
			Assert.That(core.ThreatAt(2, false), Is.EqualTo(50));
			Assert.That(core.ThreatAt(0, true), Is.EqualTo(100), "air: own 100, neighbour 0");
			Assert.That(core.ThreatAt(1, true), Is.EqualTo(50), "air: half of the 100 on region 0");
			Assert.That(core.ThreatAt(2, true), Is.EqualTo(0));
		}

		[Test]
		public void DecayBlendsTheRememberedValueOverStaleness()
		{
			// Alpha 20 from a zero history: the remembered value after one sighting of 100 is 20.
			int Published(int staleness)
			{
				var core = new ThreatFieldCore(1);
				core.Start(Field(new[] { 100 }, staleness: new[] { staleness }, alpha: 20, decay: 7500));
				Finish(core);
				return core.ThreatAt(0, false);
			}

			Assert.That(Published(0), Is.EqualTo(100), "a fresh sighting is the current threat");
			Assert.That(Published(3750), Is.EqualTo(60), "half-stale is halfway to the remembered 20");
			Assert.That(Published(7500), Is.EqualTo(20), "fully stale is the remembered value");
			Assert.That(Published(9000), Is.EqualTo(20), "staleness past the decay clamps to the remembered value");
		}

		[Test]
		public void OnlyTheWriterPublishes()
		{
			var board = new TeamThreatBoard(1);
			var field = Field(new[] { 40 });

			Assert.That(board.Publish(1, 0, 1, field, 100), Is.False, "member 1 is not the writer (member 0 lives)");
			Assert.That(board.Generation, Is.EqualTo(int.MinValue), "nothing published by a non-writer");
			Assert.That(board.Publish(0, 0, 1, field, 100), Is.True, "member 0 is the writer");
			Assert.That(board.ThreatAt(0, false), Is.EqualTo(40));
			Assert.That(board.Generation, Is.EqualTo(1));
		}

		[Test]
		public void NoLivingWriterMeansNoPublish()
		{
			var board = new TeamThreatBoard(1);
			Assert.That(board.Publish(0, -1, 1, Field(new[] { 40 }), 100), Is.False, "writerAt -1: every member is defeated");
			Assert.That(board.Generation, Is.EqualTo(int.MinValue));
		}

		[Test]
		public void WriterHandOverMidCycleMatchesASingleWriter()
		{
			var first = Field(new[] { 0, 100, 0, 30 }, alpha: 20, spread: 50);
			var second = Field(new[] { 80, 0, 60, 10 }, staleness: new[] { 0, 3000, 0, 9000 }, alpha: 20, spread: 50);

			// Member 0 writes; then member 0 is defeated and member 1 (the lowest living index) takes over.
			var single = new TeamThreatBoard(4);
			Assert.That(single.Publish(0, 0, 1, first, 100), Is.True);
			Assert.That(single.Publish(0, 0, 2, second, 100), Is.True);

			var handed = new TeamThreatBoard(4);
			Assert.That(handed.Publish(0, 0, 1, first, 100), Is.True);
			Assert.That(handed.Publish(0, 0, 2, second, 1), Is.False, "member 0 runs one step of generation 2");

			var done = false;
			for (var k = 0; k < 50 && !done; k++)
				done = handed.Publish(1, 1, 2, second, 1);

			Assert.That(done, Is.True, "member 1 completes the cycle");
			Assert.That(Values(handed, 4), Is.EqualTo(Values(single, 4)), "same field whichever member wrote it");
		}

		[Test]
		public void GenerationChangingEveryTickStillPublishes()
		{
			// Regression for the generation lifetime: the team memory moves its generation on every tick. The open cycle must keep its page
			// progress and publish the generation it started with (2), not restart each tick and never finish.
			var board = new TeamThreatBoard(3);
			var atGen2 = Field(new[] { 20, 20, 20 });
			Assert.That(board.Publish(0, 0, 2, atGen2, 1), Is.False);

			var completed = false;
			for (var gen = 3; gen < 3 + 10 && !completed; gen++)
				completed = board.Publish(0, 0, gen, Field(new[] { 90, 90, 90 }), 1);

			Assert.That(completed, Is.True, "the cycle completes although the generation moved on every call");
			Assert.That(board.Generation, Is.EqualTo(2), "it publishes the generation it started with");
			Assert.That(board.ThreatAt(1, false), Is.EqualTo(20), "the values are the started cycle's snapshot");
		}

		// N3 (Frontrunner, M3-d D2 step 1): a hand-over while the generation moves, with the new writer running the cycle. The hand-over restarts
		// the open cycle at the new writer's generation; later calls move the generation, and the cycle keeps its start generation to the end.
		[Test]
		public void HandOverWhileTheGenerationMovesPublishesTheNewWritersStartGeneration()
		{
			var first = Field(new[] { 0, 100, 0, 30 }, alpha: 20, spread: 50);
			var newWriter = Field(new[] { 80, 0, 60, 10 }, staleness: new[] { 0, 3000, 0, 9000 }, alpha: 20, spread: 50);

			var board = new TeamThreatBoard(4);
			Assert.That(board.Publish(0, 0, 2, first, 1), Is.False, "member 0 opens generation 2 and takes one step");

			// Member 0 is defeated; member 1 is the lowest living index. Its first call restarts the open cycle at generation 3.
			Assert.That(board.Publish(1, 1, 3, newWriter, 1), Is.False, "the restarted cycle takes one step");
			Assert.That(board.Generation, Is.EqualTo(int.MinValue), "a partial restarted cycle is not published");

			// The generation moves on every later call of the new writer.
			var completed = false;
			var generation = 4;
			for (var k = 0; k < 50 && !completed; k++, generation++)
				completed = board.Publish(1, 1, generation, newWriter, 1);

			Assert.That(completed, Is.True, "the cycle completes although the generation moved on every call");
			Assert.That(generation, Is.GreaterThan(5), "the generation moved on several of the new writer's calls");
			Assert.That(board.Generation, Is.EqualTo(3), "it publishes the generation the hand-over restarted it at");
			Assert.That(board.Publish(0, 1, generation, newWriter, 1), Is.False, "the defeated member 0 cannot publish");

			var single = new TeamThreatBoard(4);
			var singleDone = false;
			for (var k = 0; k < 50 && !singleDone; k++)
				singleDone = single.Publish(0, 0, 3, newWriter, 1);

			Assert.That(singleDone, Is.True);
			Assert.That(Values(board, 4), Is.EqualTo(Values(single, 4)), "the new writer's snapshot, as a single writer at generation 3 publishes it");
		}

		// N1 (Frontrunner, M3-d D2 step 1): the reader gets Generation as the start generation of the last complete cycle, which lags the
		// memory generation. Its gate is "a cycle has published", never equality with the memory generation.
		[Test]
		public void TheReaderGatesOnAPublishedCycleNotOnGenerationEquality()
		{
			var situation = RepoText("OpenRA.Mods.Cameo/Traits/BotModules/BotSituation.cs");
			Assert.That(situation, Does.Contain("threatBoard.Generation != int.MinValue"));
			Assert.That(situation, Does.Not.Contain("threatBoard.Generation =="));
		}

		[Test]
		public void StartedInputIsFrozenAgainstCallerChanges()
		{
			var board = new TeamThreatBoard(3);
			var ground = new[] { 10, 10, 10 };
			var input = Field(ground);
			Assert.That(board.Publish(0, 0, 1, input, 1), Is.False);

			// The caller reuses its arrays between pages; the cycle must keep the values it copied at start.
			ground[0] = 99;
			ground[1] = 99;
			ground[2] = 99;

			var completed = false;
			for (var k = 0; k < 10 && !completed; k++)
				completed = board.Publish(0, 0, 1, input, 1);

			Assert.That(completed, Is.True);
			Assert.That(Values(board, 3)[0], Is.EqualTo(10), "the copied snapshot, not the mutated array");
		}

		[Test]
		public void PagedCycleKeepsReadersOnTheLastCompleteValues()
		{
			var board = new TeamThreatBoard(3);
			Assert.That(board.Publish(0, 0, 1, Field(new[] { 10, 10, 10 }), 100), Is.True);

			var next = Field(new[] { 50, 50, 50 });

			// Three regions take six steps: five partial calls, then the publishing call.
			for (var k = 0; k < 5; k++)
			{
				Assert.That(board.Publish(0, 0, 2, next, 1), Is.False, "a partial cycle is not published");
				Assert.That(board.ThreatAt(1, false), Is.EqualTo(10), "readers keep the last complete cycle");
			}

			Assert.That(board.Publish(0, 0, 2, next, 1), Is.True, "the sixth step publishes");
			Assert.That(board.ThreatAt(1, false), Is.EqualTo(50));
		}

		[Test]
		public void GenerationIsPublishedOnce()
		{
			var board = new TeamThreatBoard(1);
			Assert.That(board.Publish(0, 0, 1, Field(new[] { 10 }), 100), Is.True);
			Assert.That(board.Publish(0, 0, 1, Field(new[] { 99 }), 100), Is.False,
				"a published generation is not published again");
			Assert.That(board.ThreatAt(0, false), Is.EqualTo(10));

			Assert.That(board.Publish(0, 0, 2, Field(new[] { 99 }), 100), Is.True, "a new generation publishes");
			Assert.That(board.ThreatAt(0, false), Is.EqualTo(99));
		}

		[Test]
		public void ThreatIsZeroOutsideTheField()
		{
			var board = new TeamThreatBoard(2);
			Assert.That(board.ThreatAt(0, false), Is.Zero, "nothing published yet");
			Assert.That(board.ThreatAt(-1, false), Is.Zero);
			Assert.That(board.ThreatAt(2, true), Is.Zero);
		}
	}
}
