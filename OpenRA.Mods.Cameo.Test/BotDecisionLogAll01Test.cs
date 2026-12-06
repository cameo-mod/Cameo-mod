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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// BDL-ALL-02 (USER: "all states from ALL bot modules"): a state line per enabled bot module, the economy/army series and every unit pick
	// (the team-lead hold reason is W1-LOG-01's). Source pins read the copies under source/.
	[TestFixture]
	public sealed class BotDecisionLogAll01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void AnEveryCallNoteWritesEachTimeAndStillCounts()
		{
			var t = new BotDecisionReasonTracker("pick");
			Assert.That(t.Note(10, "m", 1, "queued", every: true), Is.Not.Null);
			Assert.That(t.Note(11, "m", 1, "queued", every: true), Is.Not.Null);
			Assert.That(t.Note(12, "m", 1, "queued"), Is.Null, "the change-only form is unchanged");
			Assert.That(t.Describe(BotDecisionLine.Begin("state", 300, "m")).Build(), Does.Contain("\"pick_counts\":\"queued=3\""));
		}

		[Test]
		public void EveryPickOfAUnitIsWrittenAndTheRefusalReasonIsJoinedOnlyWithTheLogOn()
		{
			var log = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.DecisionLog.cs");
			Assert.That(log, Does.Contain("NotePick(queue, \"queued\", name, fullCost, refused, true);"));
			Assert.That(log, Does.Contain("NotePick(queue, \"refused_\", name, fullCost, refused, true, why);"));
			Assert.That(log, Does.Contain("NotePick(queue, \"no_candidate\", null, 0, refused, false);"));
			Assert.That(log, Does.Contain("NotePick(queue, \"empty\", null, 0, refused, false);"));
			Assert.That(log, Does.Not.Contain("\"refused_\" + why"));

			var body = log[log.IndexOf("void NotePick(", StringComparison.Ordinal)..];
			Assert.That(body.IndexOf("if (!DecisionLogOn || queue == null)", StringComparison.Ordinal),
				Is.LessThan(body.IndexOf("reason += why;", StringComparison.Ordinal)), "the string is built after the log check");
		}

		[Test]
		public void TheBotWritesModuleStatesAndSeriesOnlyWhileTheLogRuns()
		{
			var bot = Source("mods/Cameo/Traits/ModularBot.cs");
			Assert.That(bot, Does.Contain("\t\t\tRegisterModuleLog(p);\n\t\t}\n"), "armed at the end of Activate");
			Assert.That(bot, Does.Contain("\t\t\tif (moduleLogOn)\n\t\t\t\tCountQueuedOrder(item.Issuer);\n"), "orders are counted only with the log on");
			Assert.That(bot, Does.Contain("\t\t\t\t\t\tif (moduleLogOn)\n\t\t\t\t\t\t{\n\t\t\t\t\t\t\tvar started = System.Diagnostics.Stopwatch.GetTimestamp();"),
				"a normal build times a module only with the log on");

			var log = Source("mods/Cameo/Traits/ModularBot.DecisionLog.cs");
			Assert.That(log, Does.Contain("if (decisionHub?.Decisions.Enabled != true)\n\t\t\t\treturn;\n\n\t\t\tmoduleLogOn = true;"));
			Assert.That(log, Does.Contain("BotDecisionLine.Begin(\"series\", tick, \"modular_bot\")"));
			foreach (var field in new[] { "\"cash\"", "\"army_value\"", "\"own_units\"", "\"units_lost\"", "\"buildings_lost\"", "\"deaths_cost\"",
				"\"enemy_seen_unit_value\"", "\"enemy_seen_building_value\"", "\"module_state\"", "\"orders\"", "\"us_total\"", "\"us_max\"" })
				Assert.That(log, Does.Contain(field), field);

			// Observation only: what the player can see now, no order, no random draw, no latch.
			Assert.That(log, Does.Contain("a.CanBeViewedByPlayer(player)"));
			foreach (var banned in new[] { "QueueOrder", "IssueOrder", "random", ".Off(" })
				Assert.That(log, Does.Not.Contain(banned), banned);
		}

		[Test]
		public void TheModuleHookIsOptionalAndAFailingHookDoesNotStopTheRest()
		{
			var log = Source("mods/Cameo/Traits/ModularBot.DecisionLog.cs");
			Assert.That(log, Does.Contain("if (t is IBotModuleStateLog hook)"));
			Assert.That(log, Does.Contain("line.Str(\"hook_error\", e.GetType().Name);"));
		}
	}
}
