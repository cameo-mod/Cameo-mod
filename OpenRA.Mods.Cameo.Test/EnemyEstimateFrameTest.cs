#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT_ARMY_ESTIMATE E1-b (design a6f14862 section 3; addendum 05 items 2 and 4, Terra review 33A3749A): the published frame and the seam.
	[TestFixture]
	public class EnemyEstimateFrameTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// Terra item 2: candidate storage that does not allocate, and membership that needs no invalidation because every pass writes it again.
		[Test]
		public void TheCandidatesAreRewrittenInPlaceAtEveryPassAndTheStorageIsNeverReplaced()
		{
			var frame = new EnemyEstimateFrame(4, 6);
			var storage = frame.CandidateStorage;
			Assert.That(storage.Length, Is.EqualTo(6), "the map's spawn count, allocated once");

			for (var pass = 0; pass < 100; pass++)
			{
				frame.Begin(pass, new CPos(0, 0), 1000);
				Assert.That(frame.CandidateCount, Is.EqualTo(0), "a pass starts with no candidate: nothing of the last pass survives");

				// The team changes between passes with the same team size (an ally swapped for another): a different cell drops out.
				for (var i = 0; i < 6; i++)
					if (i != pass % 6)
						frame.AddCandidate(new CPos(10 * i, 5));

				Assert.That(frame.CandidateCount, Is.EqualTo(5));
				Assert.That(frame.CandidateStorage, Is.SameAs(storage), "no resize, no new array");
				for (var i = 0; i < frame.CandidateCount; i++)
					Assert.That(frame.CandidateStorage[i], Is.Not.EqualTo(new CPos(10 * (pass % 6), 5)), "the team's own start is not a candidate in this pass");
			}

			// More cells than the storage holds are dropped, never grown into.
			frame.Begin(200, new CPos(0, 0), 1000);
			for (var i = 0; i < 9; i++)
				frame.AddCandidate(new CPos(i, i));
			Assert.That(frame.CandidateCount, Is.EqualTo(6));
			Assert.That(frame.CandidateStorage, Is.SameAs(storage));

			// The host writes the candidates from the relations and home cells of the moment, at every pass, and keeps no key to invalidate.
			var seam = Source("mods/Cameo/Traits/BotModules/BotFogMemory.EstimateSeam.cs");
			Assert.That(seam, Does.Contain("if ((member == viewer || member.IsAlliedWith(viewer)) && member.HomeLocation == spawn)"));
			Assert.That(seam, Does.Contain("estimateBack.Begin(tick, viewer.HomeLocation, EstimatePlacePermille());"));
			var begin = seam.Substring(seam.IndexOf("internal void EstimateFrameBegin(int tick)", StringComparison.Ordinal));
			begin = begin.Substring(0, begin.IndexOf("void EstimatePublish(", StringComparison.Ordinal));
			var once = begin.IndexOf("if (estimateBack == null)", StringComparison.Ordinal);
			Assert.That(once, Is.GreaterThan(0));
			Assert.That(begin.IndexOf("new EnemyEstimateFrame(", StringComparison.Ordinal), Is.GreaterThan(once), "the frames are allocated only inside the first-call block");
			Assert.That(begin.Substring(begin.IndexOf("estimateBack.Begin(", StringComparison.Ordinal)), Does.Not.Contain("new ").And.Not.Contain("ToArray").And.Not.Contain("ToList"),
				"after the first call the pass start allocates nothing");
		}

		// Terra item 4: one snapshot per decision. A reader holds the published frame while the next pass is written into the other one.
		[Test]
		public void APassIsPublishedWholeByOneReferenceSwap()
		{
			var front = new EnemyEstimateFrame(3, 2);
			var back = new EnemyEstimateFrame(3, 2);
			front.Begin(100, new CPos(0, 0), 1000);
			front.AddCandidate(new CPos(50, 50));
			front.SetEnemy(1, 5000, 2000, 300, 40, 90, false, CPos.Zero);

			// The next pass is half written: the alliance changed (another candidate, another enemy slot). The held frame does not move.
			back.Begin(250, new CPos(0, 0), 1000);
			back.AddCandidate(new CPos(80, 10));
			back.SetEnemy(2, 7000, 1000, 0, 10, 240, false, CPos.Zero);
			Assert.That(front.Tick, Is.EqualTo(100));
			Assert.That(front.Army(1), Is.EqualTo(5000));
			Assert.That(front.Army(2), Is.EqualTo(0));
			Assert.That(front.CandidateStorage[0], Is.EqualTo(new CPos(50, 50)), "old values with the old candidates");
			Assert.That(back.Army(1), Is.EqualTo(0), "a slot the new pass did not write reads 0: no value leaks from an older pass");
			Assert.That(back.Total, Is.EqualTo(7000));

			var seam = Source("mods/Cameo/Traits/BotModules/BotFogMemory.EstimateSeam.cs");
			Assert.That(seam, Does.Contain("(estimateFront, estimateBack) = (estimateBack, estimateFront);\n\t\t\testimatePublished = true;"));
			Assert.That(seam, Does.Contain("internal EnemyEstimateFrame EstimateCurrent => estimatePublished ? estimateFront : null;"), "not armed before the first full pass");
			Assert.That(seam, Does.Contain("if (!estimatePassOpen || enemy.WinState == WinState.Lost)\n\t\t\t\treturn;"), "a defeated enemy reads 0 and leaves the total");

			// The pass brackets the rebuild loop: relations are read once at its start, the swap comes after the last enemy.
			var master = Source("mods/Cameo/Traits/BotModules/BotSituation.cs");
			var open = master.IndexOf("fogMemory.EstimateFrameBegin(tick);", StringComparison.Ordinal);
			var loop = master.IndexOf("fogMemory.AdvanceEstimate(enemy, tick, estimateOwn);", StringComparison.Ordinal);
			var close = master.IndexOf("fogMemory.EstimateFrameEnd();", StringComparison.Ordinal);
			Assert.That(open, Is.GreaterThan(0).And.LessThan(loop));
			Assert.That(close, Is.GreaterThan(loop));
		}

		[Test]
		public void TheGettersReadZeroForAnUnknownSlotAndHoldNoLoop()
		{
			var frame = new EnemyEstimateFrame(3, 0);
			frame.Begin(500, new CPos(0, 0), 1000);
			frame.SetEnemy(1, 4000, 1500, 200, 30, 440, false, CPos.Zero);
			frame.SetEnemy(7, 9000, 9000, 0, 0, 0, false, CPos.Zero);
			Assert.That(frame.Total, Is.EqualTo(4000), "a slot outside the frame is ignored");
			Assert.That(frame.Army(-1), Is.EqualTo(0));
			Assert.That(frame.Army(0), Is.EqualTo(0));
			Assert.That(frame.Unlocated(1), Is.EqualTo(1500));
			Assert.That(frame.SeenNow(1), Is.EqualTo(200));
			Assert.That(frame.RateMilli(1), Is.EqualTo(30));
			Assert.That(frame.AgeTicks(1), Is.EqualTo(60));
			Assert.That(frame.AgeTicks(0), Is.EqualTo(int.MaxValue), "never seen");

			// Writing a slot twice in one pass keeps the total right.
			frame.SetEnemy(1, 1000, 0, 0, 0, -1, false, CPos.Zero);
			Assert.That(frame.Total, Is.EqualTo(1000));
			Assert.That(frame.AgeTicks(1), Is.EqualTo(int.MaxValue));

			var master = Source("mods/Cameo/Traits/BotModules/BotSituation.cs");
			var from = master.IndexOf("// E1-b seam begin.", StringComparison.Ordinal);
			var to = master.IndexOf("// E1-b seam end.", StringComparison.Ordinal);
			Assert.That(from, Is.GreaterThan(0).And.LessThan(to));
			var getters = master.Substring(from, to - from);
			Assert.That(getters, Does.Not.Contain("foreach").And.Not.Contain("for (").And.Not.Contain("while").And.Not.Contain("Remembered(").And.Not.Contain(".Where("));
			Assert.That(getters, Does.Contain("bool IBotEnemyStrengthEstimate.Armed => !IsTraitDisabled && fogMemory.EstimateArmed;"));
			Assert.That(getters, Does.Contain("UnlocatedAt(player.World.Map.Clamp(cell))"), "a cell outside the map is clamped first");
		}

		[Test]
		public void UnlocatedAtSharesByDistanceAndFallsBackToTheNearestStartCellThenToTheNeutralHalf()
		{
			var frame = new EnemyEstimateFrame(3, 2);

			// A remembered base at (100, 0), the own home at (0, 0), 1000 unlocated.
			frame.Begin(1, new CPos(0, 0), 1000);
			frame.SetEnemy(1, 1000, 1000, 0, 0, -1, true, new CPos(100, 0));
			Assert.That(frame.UnlocatedAt(new CPos(0, 0)), Is.EqualTo(0), "at the own home: distance to home 0");
			Assert.That(frame.UnlocatedAt(new CPos(100, 0)), Is.EqualTo(1000), "at the enemy base: the whole of it");
			Assert.That(frame.UnlocatedAt(new CPos(25, 0)), Is.EqualTo(250));

			// The learned place share scales it.
			frame.Begin(2, new CPos(0, 0), 400);
			frame.SetEnemy(1, 1000, 1000, 0, 0, -1, true, new CPos(100, 0));
			Assert.That(frame.UnlocatedAt(new CPos(100, 0)), Is.EqualTo(400));

			// No remembered base: the nearest candidate start cell is the base point.
			frame.Begin(3, new CPos(0, 0), 1000);
			frame.AddCandidate(new CPos(0, 200));
			frame.AddCandidate(new CPos(100, 0));
			frame.SetEnemy(1, 1000, 1000, 0, 0, -1, false, CPos.Zero);
			Assert.That(frame.UnlocatedAt(new CPos(100, 0)), Is.EqualTo(1000));
			Assert.That(frame.UnlocatedAt(new CPos(75, 0)), Is.EqualTo(750));

			// Zero candidates and no base: the neutral half everywhere; no position is invented and nothing divides by zero.
			frame.Begin(4, new CPos(0, 0), 1000);
			frame.SetEnemy(1, 1000, 1000, 0, 0, -1, false, CPos.Zero);
			Assert.That(frame.UnlocatedAt(new CPos(0, 0)), Is.EqualTo(500));
			Assert.That(frame.UnlocatedAt(new CPos(90, 90)), Is.EqualTo(500));
			Assert.That(EnemyEstimateFrame.ShareAt(0, 0, true), Is.EqualTo(500), "both distances zero");
			Assert.That(EnemyEstimateFrame.ShareAt(30, 10, false), Is.EqualTo(500), "no base point");

			// Two enemies add up; an enemy with nothing unlocated adds nothing.
			frame.Begin(5, new CPos(0, 0), 1000);
			frame.SetEnemy(0, 500, 0, 0, 0, -1, true, new CPos(100, 0));
			frame.SetEnemy(1, 1000, 1000, 0, 0, -1, true, new CPos(100, 0));
			frame.SetEnemy(2, 2000, 2000, 0, 0, -1, true, new CPos(100, 0));
			Assert.That(frame.UnlocatedAt(new CPos(50, 0)), Is.EqualTo(1500));
		}

		[Test]
		public void ProductsAndSumsSaturateInsteadOfWrapping()
		{
			var half = long.MaxValue / 2;
			Assert.That(EnemyEstimateFrame.SatMul(half, 2), Is.EqualTo(long.MaxValue - 1), "just below the limit: exact");
			Assert.That(EnemyEstimateFrame.SatMul(half + 1, 2), Is.EqualTo(long.MaxValue), "just above: saturated");
			Assert.That(EnemyEstimateFrame.SatMul(0, long.MaxValue), Is.EqualTo(0));
			Assert.That(EnemyEstimateFrame.SatMul(-5, 3), Is.EqualTo(0));
			Assert.That(EnemyEstimateFrame.SatAdd(long.MaxValue - 1, 1), Is.EqualTo(long.MaxValue), "exactly the limit");
			Assert.That(EnemyEstimateFrame.SatAdd(long.MaxValue - 1, 2), Is.EqualTo(long.MaxValue), "past it: saturated");
			Assert.That(EnemyEstimateFrame.SatAdd(-3, 4), Is.EqualTo(4));

			// A huge unlocated value cannot wrap the query or the total.
			var frame = new EnemyEstimateFrame(2, 0);
			frame.Begin(1, new CPos(0, 0), 1000);
			frame.SetEnemy(0, long.MaxValue, long.MaxValue, 0, 0, -1, true, new CPos(10, 0));
			frame.SetEnemy(1, long.MaxValue, long.MaxValue, 0, 0, -1, true, new CPos(10, 0));
			Assert.That(frame.Total, Is.EqualTo(long.MaxValue));
			Assert.That(frame.UnlocatedAt(new CPos(10, 0)), Is.GreaterThan(0));
		}
	}
}
