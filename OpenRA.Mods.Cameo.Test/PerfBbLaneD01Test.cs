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
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA;
using OpenRA.Mods.CA;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>PERF-BB-01 lane D (#9): the IsAreaAvailable memo answers exactly as the uncached function would, and recomputes on every change of the owned cells.</summary>
	[TestFixture]
	public sealed class PerfBbLaneD01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file));

		static (uint Id, CPos Cell)[] Owned() => new[] { (1u, new CPos(3, 4)), (2u, new CPos(9, 9)) };

		[Test]
		public void WaterScanStopsAtTheFirstSuitablePatch()
		{
			var first = new CPos(3, 4);
			var match = new CPos(4, 4);

			IEnumerable<CPos> Cells()
			{
				yield return first;
				yield return match;
				throw new InvalidOperationException("The tile after the first suitable patch must not be read.");
			}

			var tested = new List<CPos>();
			Assert.That(AIUtils.HasTerrainPatch(Cells(), cell =>
			{
				tested.Add(cell);
				return cell == match;
			}), Is.True);
			Assert.That(tested, Is.EqualTo(new[] { first, match }));
			Assert.That(AIUtils.HasTerrainPatch(new[] { first }, cell => cell == match), Is.False);
		}

		[Test]
		public void UnchangedOwnedListReusesTheStoredAnswer()
		{
			var memo = new AreaAvailabilityMemo<int>();
			var runs = 0;
			bool Compute() { runs++; return true; }

			Assert.That(memo.Resolve(7, Owned(), Compute), Is.True);
			Assert.That(memo.Resolve(7, Owned(), Compute), Is.True);
			Assert.That(memo.Resolve(7, Owned(), Compute), Is.True);
			Assert.That(runs, Is.EqualTo(1));
			Assert.That(memo.Recomputes, Is.EqualTo(1));
		}

		[Test]
		public void ChangedCellRecomputes()
		{
			var memo = new AreaAvailabilityMemo<int>();
			var answer = true;
			bool Compute() => answer;

			Assert.That(memo.Resolve(7, Owned(), Compute), Is.True);
			answer = false;
			var moved = Owned();
			moved[1] = (2u, new CPos(10, 9));
			Assert.That(memo.Resolve(7, moved, Compute), Is.False);
			Assert.That(memo.Recomputes, Is.EqualTo(2));
		}

		[Test]
		public void ChangedIdOrOrderRecomputes()
		{
			var memo = new AreaAvailabilityMemo<int>();
			var runs = 0;
			bool Compute() { runs++; return true; }

			memo.Resolve(7, Owned(), Compute);
			var renamed = Owned();
			renamed[0] = (5u, renamed[0].Cell);
			memo.Resolve(7, renamed, Compute);
			var reordered = Owned();
			(reordered[0], reordered[1]) = (reordered[1], reordered[0]);
			memo.Resolve(7, reordered, Compute);
			Assert.That(runs, Is.EqualTo(3));
		}

		[Test]
		public void AddedOrRemovedOwnedCellRecomputes()
		{
			var memo = new AreaAvailabilityMemo<int>();
			var runs = 0;
			bool Compute() { runs++; return true; }

			memo.Resolve(7, Owned(), Compute);
			var grown = new[] { (1u, new CPos(3, 4)), (2u, new CPos(9, 9)), (3u, new CPos(12, 2)) };
			memo.Resolve(7, grown, Compute);
			memo.Resolve(7, new[] { (1u, new CPos(3, 4)) }, Compute);
			memo.Resolve(7, Array.Empty<(uint Id, CPos Cell)>(), Compute);
			Assert.That(runs, Is.EqualTo(4));
		}

		[Test]
		public void KeysDoNotEvictEachOther()
		{
			var memo = new AreaAvailabilityMemo<int>();
			var runs = 0;
			bool Compute() { runs++; return true; }

			// Two (trait, radius) keys alternate over the same owned list, as the manager's six call sites do in one sweep.
			for (var i = 0; i < 5; i++)
			{
				memo.Resolve(3, Owned(), Compute);
				memo.Resolve(5, Owned(), Compute);
			}

			Assert.That(runs, Is.EqualTo(2));
		}

		[Test]
		public void StoredAnswerFollowsTheComputedValueNotTheKey()
		{
			var memo = new AreaAvailabilityMemo<int>();
			Assert.That(memo.Resolve(1, Owned(), () => false), Is.False);
			Assert.That(memo.Resolve(2, Owned(), () => true), Is.True);
			Assert.That(memo.Resolve(1, Owned(), () => throw new InvalidOperationException("must be cached")), Is.False);
		}

		[Test]
		public void EverySiteRoutesThroughTheMemo()
		{
			var manager = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			var pipeline = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01Cycle.cs");

			// Only the helper may call the uncached function in the manager, and none in the pipeline partial.
			Assert.That(Regex.Matches(manager, @"AIUtils\.IsAreaAvailable<").Count, Is.EqualTo(1));
			Assert.That(Regex.Matches(pipeline, @"AIUtils\.IsAreaAvailable<").Count, Is.Zero);

			// Six sites in all: the helper definition + five manager calls (BaseProvider and four GivesBuildableArea), and one call in the pipeline partial.
			Assert.That(Regex.Matches(manager, @"(?<![A-Za-z.])AreaAvailable<").Count, Is.EqualTo(6));
			Assert.That(Regex.Matches(pipeline, @"(?<![A-Za-z.])AreaAvailable<").Count, Is.EqualTo(1));
			Assert.That(manager, Does.Contain("readonly AreaAvailabilityMemo<(Type Trait, int Radius, FrozenSet<string> Terrain)> areaMemo"));
		}

		[Test]
		public void MemoComparesIdAndCellAndNeverHashes()
		{
			var memo = Source("mods/CA/AreaAvailabilityMemo.cs");
			Assert.That(memo, Does.Contain("stored[i].Id != own[i].Id || stored[i].Cell != own[i].Cell"));
			Assert.That(memo, Does.Not.Contain("GetHashCode"));
			Assert.That(memo, Does.Not.Contain("HashCode"));

			var aiUtils = Source("mods/CA/AIUtils.cs");
			Assert.That(aiUtils, Does.Contain("cells.Add((a.ActorID, a.Location));"));
		}
	}
}
