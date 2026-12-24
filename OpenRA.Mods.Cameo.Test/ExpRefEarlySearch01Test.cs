#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>EXP-REF-EARLY-SEARCH-01 (row exp_ref_early_search_01): the farther-site pass starts while the refinery is in production; the ready refinery tests the found cells again.</summary>
	[TestFixture]
	public sealed class ExpRefEarlySearch01Test
	{
		const int Batch = 48;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// The test steps of one pass, without a world: the same cursor rule as HandoffFartherPlacement with the row on.
		sealed class Pass
		{
			public int Cursor;
			public bool Skipped;
			public bool Settled;
			public int Tested;

			public (int? Site, bool Wrapped) Step(bool early, int count, Func<int, bool> legal)
			{
				if (early && Settled)
					return (null, false);

				var end = Math.Min(count, Cursor + Batch);
				int? found = null;
				for (var i = Cursor; i < end && found == null; i++)
				{
					Tested++;
					if (legal(i))
						found = i;
				}

				if (early || (Skipped && found == null && end >= count))
				{
					(Cursor, Skipped, Settled) = ExpRefEarlySearchCA.Next(early, found.HasValue, Cursor, end, count);
					return (null, false);
				}

				if (found != null)
					return (found, false);

				if (end >= count)
					return (null, true);

				Cursor = end;
				return (null, false);
			}
		}

		[Test]
		public void CursorRule()
		{
			Assert.That(ExpRefEarlySearchCA.Next(true, true, 96, 144, 300), Is.EqualTo((96, true, true)), "the batch with a legal cell is kept for the ready refinery");
			Assert.That(ExpRefEarlySearchCA.Next(true, true, 0, 48, 300), Is.EqualTo((0, false, true)), "nothing was skipped before the first batch");
			Assert.That(ExpRefEarlySearchCA.Next(true, false, 0, 48, 300), Is.EqualTo((48, true, false)));
			Assert.That(ExpRefEarlySearchCA.Next(true, false, 0, 0, 300), Is.EqualTo((0, false, false)), "no budget left: nothing moved");
			Assert.That(ExpRefEarlySearchCA.Next(true, false, 288, 300, 300), Is.EqualTo((0, false, true)), "the early pass ends without a word and rests");
			Assert.That(ExpRefEarlySearchCA.Next(false, false, 288, 300, 300), Is.EqualTo((0, false, false)), "the ready refinery starts a list with skipped cells again");
		}

		[Test]
		public void AReadyRefineryTakesTheFoundSiteAtItsFirstTestStep()
		{
			var pass = new Pass();
			for (var i = 0; i < 20; i++)
				Assert.That(pass.Step(true, 300, c => c == 200), Is.EqualTo(((int?)null, false)), "an early step never hands out a site");

			Assert.That(pass.Tested, Is.LessThanOrEqualTo(300), "a settled pass tests nothing more");
			Assert.That(pass.Step(false, 300, c => c == 200), Is.EqualTo(((int?)200, false)));
		}

		[Test]
		public void TheSiteIsLegalWhenTheRefineryIsReady()
		{
			// Every pair of (legal in production, legal at ready) site: the site handed out is legal at ready, and "no site" comes only when no cell is legal then.
			foreach (var before in new[] { -1, 0, 47, 48, 130, 299 })
				foreach (var after in new[] { -1, 0, 47, 48, 130, 299 })
					foreach (var earlySteps in new[] { 0, 1, 3, 7, 40 })
					{
						var pass = new Pass();
						for (var i = 0; i < earlySteps; i++)
							pass.Step(true, 300, c => c == before);

						(int? Site, bool Wrapped) result = (null, false);
						var steps = 0;
						while (result.Site == null && !result.Wrapped && steps < 50)
						{
							result = pass.Step(false, 300, c => c == after);
							steps++;
						}

						Assert.That(result.Site, Is.EqualTo(after < 0 ? null : (int?)after), $"{before} -> {after}, {earlySteps} early steps");
						Assert.That(result.Wrapped, Is.EqualTo(after < 0));
						Assert.That(steps, Is.LessThanOrEqualTo(14), "at most the rest of one pass and one whole pass of 7 steps");
					}
		}

		[Test]
		public void AnEarlyAskTakesNothingFromTheReadyPace()
		{
			var txn = new ExpansionRefineryTxn();
			Assert.That(txn.FartherScanOpen(1, 100), Is.False, "no record");
			txn.Open(1, 10, new CPos(5, 5), new CPos(9, 9), false, 100);
			Assert.That(txn.FartherScanOpen(1, 100), Is.True);
			Assert.That(txn.FartherScanDue(1, 100, 50), Is.True, "an early ask just before ready does not put the ready step off");
			Assert.That(txn.FartherScanOpen(1, 101), Is.True, "nor does the ready pace stop the early ask");
			Assert.That(txn.FartherScanDue(1, 149, 50), Is.False);
			Assert.That(txn.FartherScanDue(1, 150, 50), Is.True, "the ready pace runs from the ready step alone");

			txn.FartherBackOff(1, 400);
			Assert.That(txn.FartherScanOpen(1, 399), Is.False, "the back-off holds the early search too");
			Assert.That(txn.FartherScanOpen(1, 400), Is.True);
			txn.NoteOrdered(1, new CPos(8, 8), 410, 2410, true);
			Assert.That(txn.FartherScanOpen(1, 500), Is.False, "an order is out");
			txn.NoteReceipt(new CPos(8, 8), 420);
			Assert.That(txn.FartherScanOpen(1, 900), Is.False, "the refinery stands");
		}

		[Test]
		public void APassBelongsToOneItemYardFieldAndRadius()
		{
			var item = new object();
			var field = new List<CPos> { new(1, 1) };
			var pass = new ExpRefEarlySearchCA.Domain(item, new CPos(5, 5), field, 14);
			Assert.That(pass == new ExpRefEarlySearchCA.Domain(item, new CPos(5, 5), field, 14), Is.True);
			Assert.That(pass == new ExpRefEarlySearchCA.Domain(new object(), new CPos(5, 5), field, 14), Is.False, "another refinery of the same type");
			Assert.That(pass == new ExpRefEarlySearchCA.Domain(item, new CPos(6, 5), field, 14), Is.False, "another yard cell");
			Assert.That(pass == new ExpRefEarlySearchCA.Domain(item, new CPos(5, 5), new List<CPos> { new(1, 1) }, 14), Is.False, "another field");
			Assert.That(pass == new ExpRefEarlySearchCA.Domain(item, new CPos(5, 5), field, 15), Is.False, "another radius");

			var queue = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			var drop = queue.IndexOf("left.Domain != new ExpRefEarlySearchCA.Domain(fartherItem, yardCell, fieldCells, radius))\n\t\t\t\tfartherScans.Remove(key);", StringComparison.Ordinal);
			var lookup = queue.IndexOf("if (!fartherScans.TryGetValue(key, out var scan))", StringComparison.Ordinal);
			Assert.That(drop, Is.GreaterThan(0));
			Assert.That(lookup, Is.GreaterThan(drop), "a pass of another domain is dropped before any result");
			Assert.That(queue, Does.Contain("Domain = new ExpRefEarlySearchCA.Domain(fartherItem, yard, fieldCells, radius),"));
		}

		[Test]
		public void TheEarlyStepComesAfterEveryQueueOfTheSweep()
		{
			var queue = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			var visit = queue.IndexOf("if (VisitPlacementQueue(bot, queue))", StringComparison.Ordinal);
			var step = queue.IndexOf("ExpRefEarlyStep();", StringComparison.Ordinal);
			var mark = queue.IndexOf("baseBuilder.BbPerfMark(BaseBuilderBotModuleCA.BbPerfMgrQueues);", StringComparison.Ordinal);
			Assert.That(visit, Is.GreaterThan(0));
			Assert.That(step, Is.GreaterThan(visit), "ready steps are taken in the visits, so none can follow the early one");
			Assert.That(mark, Is.GreaterThan(step), "its cost is counted with the queues");
			Assert.That(queue, Does.Contain("fartherStepTick = world.WorldTick;"), "every farther step is noted");
		}

		[Test]
		public void OffByDefaultAndArmedForTheGenericBot()
		{
			Assert.That(new BaseBuilderBotModuleCAInfo().ExpRefEarlySearch, Is.False);
			Assert.That(Source("packaging/ai.yaml").Split('\n').Count(l => l.Trim() == "ExpRefEarlySearch: true"), Is.EqualTo(1));
			Assert.That(AblationIds.ExpRefEarlySearch01, Is.EqualTo("exp_ref_early_search_01"));
		}

		[Test]
		public void TheSearchIsWiredBeforeReadyAndTheBusyQueueIsNamed()
		{
			var queue = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(queue, Does.Contain("var currentBuilding = queue.AllQueued().FirstOrDefault();\n\n\t\t\t// EXP-REF-EARLY-SEARCH-01"));
			Assert.That(queue, Does.Contain("ExpRefEarlySearch(queue, currentBuilding);"));
			Assert.That(queue, Does.Contain("if (early && scan.Settled)\n\t\t\t\treturn null;"));

			var row = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.ExpRefEarlySearch01.cs");
			Assert.That(row, Does.Contain("law.RefineryHandoffBlocked(yardId, \"queue_busy:\" + head.Item);"));
			Assert.That(row, Does.Contain("fartherStepTick == world.WorldTick"), "none on a tick with a ready step");
			var calls = new List<string> { "QueueOrder", "RefinerySiteCommitted", "RefineryHandoffFartherCommitted", "no_site_in_yard_build_area", "RefineryHandoffFartherCells(" };
			foreach (var call in calls)
				Assert.That(row, Does.Not.Contain(call), "an early step orders, claims and fails nothing");
		}
	}
}
