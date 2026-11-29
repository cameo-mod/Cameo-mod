#region Copyright & License Information
/*
 * Copyright 2015- OpenRA.Mods.AS Developers (see AUTHORS)
 * This file is a part of a third-party plugin for OpenRA, which is
 * free software. It is made available to you under the terms of the
 * GNU General Public License as published by the Free Software
 * Foundation. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// TACMAP-SPIKE-01 S2 slice 2 (Luna FIX): the cluster walk is resumable, one member per step, and gives the same members, in the
	// same order, as the synchronous ConnectedComponent. Each step dequeues exactly one member, so no step can cover a whole cluster.
	[TestFixture]
	public sealed class ComponentWalkTest
	{
		[Test]
		public void TheWalkVisitsTheSameMembersInTheSameOrderAsConnectedComponent()
		{
			var cells = new HashSet<CPos>();
			for (var x = 0; x < 9; x++)
				for (var y = 0; y < 6; y++)
					if ((x + 2 * y) % 5 != 4)
						cells.Add(new CPos(x, y));

			var start = new CPos(0, 0);
			var syncVisited = new HashSet<CPos> { start };
			var expected = TacticalMapBotModule.ConnectedComponent(start, cells, syncVisited);

			var visited = new HashSet<CPos> { start };
			var walk = new TacticalMapBotModule.ComponentWalk(start, cells, visited);
			var calls = 0;
			bool more;
			do
			{
				calls++;
				more = walk.Step();
			}
			while (more);

			Assert.That(walk.Members, Is.EqualTo(expected), "same members, same order");
			Assert.That(calls, Is.EqualTo(expected.Count), "one member is dequeued per step, so a step never covers the whole cluster");
		}

		[Test]
		public void TheCentroidIsOneMemberPerStepAndMatchesCentroid()
		{
			var cells = new HashSet<CPos>();
			for (var x = 0; x < 9; x++)
				for (var y = 0; y < 6; y++)
					if ((x + 2 * y) % 5 != 4)
						cells.Add(new CPos(x, y));

			var start = new CPos(0, 0);
			var members = TacticalMapBotModule.ConnectedComponent(start, cells, new HashSet<CPos> { start });

			var accumulator = new TacticalMapBotModule.CentroidAccumulator(members);
			var calls = 0;
			bool more;
			do
			{
				calls++;
				more = accumulator.Step();
			}
			while (more);

			Assert.That(accumulator.Result, Is.EqualTo(TacticalMapBotModule.Centroid(members)), "same centroid as the synchronous pass");
			Assert.That(calls, Is.EqualTo(2 * members.Count), "one member per step in the sum pass and one in the nearest pass");
		}

		[Test]
		public void ASingleCellClusterIsOneStep()
		{
			var start = new CPos(3, 3);
			var cells = new HashSet<CPos> { start };
			var visited = new HashSet<CPos> { start };
			var walk = new TacticalMapBotModule.ComponentWalk(start, cells, visited);

			Assert.That(walk.Step(), Is.False, "nothing left after the one member");
			Assert.That(walk.Members, Is.EqualTo(new[] { start }));
		}
	}
}
