#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>PERF-ALLOC-FIX2: a waiting paygo request does not price a queue without a free slot. The pick is the same as before.</summary>
	[TestFixture]
	public sealed class PaygoFullQueueSkip01Test
	{
		static readonly int[] Free = { -1, 0, 1, 2 };
		static readonly int[] Costs = { 100, 200, 300 };

		// The step before the fix: every capable queue is priced and passed on.
		static int PickAll(int[] free, int[] costs) => McvPaygoCA.CheapestFree(free, costs);

		// The step after the fix: only queues with a free slot are priced and passed on. Returns the index in the full list.
		static int PickFreeOnly(int[] free, int[] costs)
		{
			var queues = new List<int>();
			var keptFree = new List<int>();
			var keptCosts = new List<int>();
			for (var i = 0; i < free.Length; i++)
			{
				if (free[i] <= 0)
					continue;

				queues.Add(i);
				keptFree.Add(free[i]);
				keptCosts.Add(costs[i]);
			}

			var index = McvPaygoCA.CheapestFree(keptFree, keptCosts);
			return index < 0 ? -1 : queues[index];
		}

		[Test]
		public void EveryMixOfFullAndFreeQueuesGivesTheSamePick()
		{
			var states = Free.Length * Costs.Length;
			var picked = 0;
			var none = 0;
			for (var count = 0; count <= 4; count++)
			{
				var mixes = 1;
				for (var i = 0; i < count; i++)
					mixes *= states;

				for (var mix = 0; mix < mixes; mix++)
				{
					var free = new int[count];
					var costs = new int[count];
					var rest = mix;
					for (var i = 0; i < count; i++)
					{
						free[i] = Free[rest % states / Costs.Length];
						costs[i] = Costs[rest % states % Costs.Length];
						rest /= states;
					}

					var expected = PickAll(free, costs);
					if (PickFreeOnly(free, costs) != expected)
						Assert.Fail($"free [{string.Join(",", free)}] costs [{string.Join(",", costs)}]: expected {expected}");

					if (expected < 0)
						none++;
					else
						picked++;
				}
			}

			Assert.That(picked, Is.GreaterThan(0), "some mixes start in a queue");
			Assert.That(none, Is.GreaterThan(0), "some mixes find every queue full");
		}

		[Test]
		public void AFullQueueIsSkippedBeforeItIsPriced()
		{
			var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.NwPaygo.cs"));
			var start = source.IndexOf("bool TryStartPaygoRequest(", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0));
			var end = source.IndexOf("McvPaygoCA.CheapestFree(free, costs)", start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start));

			var body = source.Substring(start, end - start);
			var skip = body.IndexOf("PaygoFreeSlots(queue) <= 0", StringComparison.Ordinal);
			var price = body.IndexOf("Cost(queue, info)", StringComparison.Ordinal);
			Assert.That(skip, Is.GreaterThanOrEqualTo(0), "the full-queue skip is there");
			Assert.That(price, Is.GreaterThan(skip), "the skip comes before the price");
		}
	}
}
