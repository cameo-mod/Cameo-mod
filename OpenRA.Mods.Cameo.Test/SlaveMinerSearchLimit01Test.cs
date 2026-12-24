#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

// SLAVE-MINER-SEARCH-LIMIT-01: one candidate field of one miner per player and module visit, the longest waiting miner first; same chosen field.
// Pure tests and source pins.
using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Miner = OpenRA.Mods.Cameo.Traits.BotModules.ExpansionPlannerBotModule.SlaveMinerSite;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class SlaveMinerSearchLimit01Test
	{
		const string Planner = "mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Section(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), from);
			var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), to);
			return text[start..end];
		}

		[Test]
		public void AScanAsksOneFieldAStepAndEndsOnTheFieldOfNearest()
		{
			var fields = new List<(int, int)> { (0, 100), (0, 25), (1, 1), (0, 400) };
			var travel = new[] { 12, 30, 1, 5 };
			var asked = new List<int>();
			var scan = new Miner.FieldScan(fields, 3, 9);

			Assert.That(scan.Step(i => { asked.Add(i); return travel[i]; }), Is.True);
			Assert.That(asked, Is.EqualTo(new[] { 1 }), "one field a step");
			Assert.That(scan.Step(i => { asked.Add(i); return travel[i]; }), Is.True);
			Assert.That(scan.Step(i => { asked.Add(i); return travel[i]; }), Is.False, "three paths: ended");
			Assert.That(asked, Is.EqualTo(new[] { 1, 0, 3 }));
			Assert.That(scan.Best, Is.EqualTo(Miner.Nearest(fields, i => travel[i], 3, 9)));

			Assert.That(scan.Step(i => { asked.Add(i); return 0; }), Is.False);
			Assert.That(asked.Count, Is.EqualTo(3), "an ended scan asks no more");
		}

		[Test]
		public void AScanOverNoFieldEndsAtOnce()
		{
			var scan = new Miner.FieldScan(new List<(int, int)>(), 1, 9);

			Assert.That(scan.Step(_ => 0), Is.False);
			Assert.That(scan.Best, Is.EqualTo(-1));
		}

		[Test]
		public void TheLongestWaitingMinerGoesFirstAndAskingAgainKeepsThePlace()
		{
			var queue = new Miner.MinerQueue();

			Assert.That(queue.Add(7, false, "new", 10), Is.True);
			Assert.That(queue.Add(3, true, "empty", 11), Is.True);
			Assert.That(queue.Add(7, false, "served", 12), Is.False, "already waiting");
			Assert.That(queue.Count, Is.EqualTo(2));
			Assert.That(queue.TryPeek(out var first), Is.True);
			Assert.That((first.Id, first.Since, first.Reason), Is.EqualTo((7u, 10, "new")));

			queue.Pop();
			Assert.That(queue.Add(7, false, "served", 13), Is.True);
			Assert.That(queue.TryPeek(out var second), Is.True);
			Assert.That(second.Id, Is.EqualTo(3u), "a returning miner goes to the back");

			queue.Clear();
			Assert.That(queue.TryPeek(out _), Is.False);
		}

		[Test]
		public void TheAskAndTheLookQueueAndOnlyTheStepSearches()
		{
			var part = Source(Planner + ".SlaveMinerField01.cs");

			var ask = Section(part, "BotMcvPlan SlaveMinerAnswer(Actor mcv)", "string MinerGoalEnds(");
			Assert.That(ask, Does.Contain("minerQueue.Add(id, false, reason, tick);"));
			Assert.That(ask, Does.Not.Contain("MinerFields(").And.Not.Contain("FieldScan").And.Not.Contain("FindPathToTargetCell("));

			Assert.That(ask, Does.Contain("if (safe != null && baseCenter.HasValue && McvNearestVisibleThreatCells("), "no goal and a threat: retreat at once");
			Assert.That(part, Does.Not.Contain("minerNoField"), "the retreat does not wait for a search");

			var look = Section(part, "bool MinerFieldWaits(", "void RecordMinerSearch(");
			Assert.That(look, Does.Contain("!(minerRetryAt.TryGetValue(miner.ActorID, out var retry) && world.WorldTick < retry)"), "no field: wait before queueing again");
			Assert.That(look, Does.Contain("minerQueue.Add(miner.ActorID, true, \"empty\", world.WorldTick);"));
			Assert.That(look, Does.Not.Contain("MinerFields(").And.Not.Contain("MinerDeployCell("));

			var step = Section(part, "void SlaveMinerSearchStep(int tick)", "MinerSearch MinerSearchBegins(");
			Assert.That(step, Does.Contain("if (!minerSearchBudget.Take(tick, 1))\n\t\t\t\treturn;"), "one candidate a tick for the player");
			Assert.That(step, Does.Contain("if (search.Scan.Step(i => MinerCandidate(miner, search, i)))\n\t\t\t\treturn;"));
			Assert.That(part, Does.Contain("readonly RaidRoute.SearchBudget minerSearchBudget = new();"), "the existing budget part");
			Assert.That(Section(part, "void SlaveMinerTick(IBot bot)", "bool MinerFieldWaits("), Does.Contain("SlaveMinerSearchStep(tick);"));
		}
	}
}
