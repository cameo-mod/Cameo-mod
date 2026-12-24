// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class SafeRouteCAEngineerParityTest
	{
		[TestCase(false)]
		[TestCase(true)]
		public void SharedSearchUsesTheSameInputsAndPathOrder(bool sneak)
		{
			var from = new CPos(3, 5);
			var goal = new CPos(6, 5);
			var middle = new CPos(4, 5);
			var ring = new HashSet<CPos> { goal };
			var costs = new List<int>();
			var modes = new List<bool>();
			int Cost(CPos cell) => cell == middle ? 7 : 0;

			List<CPos> Path(CPos source, Predicate<CPos> isGoal, bool noBlockers, Func<CPos, int> cost)
			{
				Assert.That(source, Is.EqualTo(from));
				Assert.That(isGoal(goal), Is.True);
				Assert.That(isGoal(from), Is.False);
				modes.Add(noBlockers);
				costs.Add(cost(middle));
				return [goal, middle, from];
			}

			var prior = Path(from, ring.Contains, sneak, Cost);
			if ((prior[0] - from).LengthSquared > (prior[^1] - from).LengthSquared)
				prior.Reverse();

			var service = new SafeRouteCA();
			var result = service.RunSearch(new SafeRouteCA.Request(10, "gate", 7, null, 2, Cost,
				cost => Path(from, ring.Contains, sneak, cost), NormalizeFrom: from, CountDistinct: true));

			Assert.That(result.Status, Is.EqualTo(SafeRouteCA.Status.Found));
			Assert.That(result.Path, Is.EqualTo(prior));
			Assert.That(costs, Is.EqualTo(new[] { 7, 7 }));
			Assert.That(modes, Is.EqualTo(new[] { sneak, sneak }));
		}

		[Test]
		public void RememberedOverrunSpendsCallerSlotWithoutSearching()
		{
			var service = new SafeRouteCA();
			var from = new CPos(1, 1);
			var next = new CPos(2, 1);
			var request = new SafeRouteCA.Request(10, "rank", 0, null, 1, _ => 0, cost =>
			{
				cost(from);
				cost(next);
				return [next, from];
			}, OverrunHoldTicks: 300, MemoOwner: "family", OverrunKey: 7);

			Assert.That(service.TakeCallerSlot(10, "family", () => 1, 0, out _), Is.True);
			Assert.That(service.RunSearch(request).Status, Is.EqualTo(SafeRouteCA.Status.Overrun));
			Assert.That(service.TakeCallerSlot(11, "family", () => 1, 0, out _), Is.True);
			Assert.That(service.OverrunHeld(11, "family", 7), Is.True);
			Assert.That(service.Left(11, "family", 1), Is.False);
			Assert.That(service.Used(11, "family"), Is.EqualTo(1));
			Assert.That(service.Used(11), Is.Zero);
		}

		[Test]
		public void VisitWideRefusalNeverCreatesAnOverrunHold()
		{
			var service = new SafeRouteCA();
			var result = service.RunSearch(new SafeRouteCA.Request(10, "gate", 7, null, 3,
				_ => throw new SafeRouteCA.DeferSearch(),
				cost => { cost(new CPos(2, 3)); return []; }, OverrunHoldTicks: 300));

			Assert.That(result.Status, Is.EqualTo(SafeRouteCA.Status.Deferred));
			Assert.That(service.OverrunHeld(11, "gate", 7), Is.False);
		}
	}
}
