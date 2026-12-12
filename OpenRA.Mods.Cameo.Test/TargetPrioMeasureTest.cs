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
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// FOCUS-FIRE P0 part A: the measuring rows of the target-priority planner are observation only. Source pins read the copies under source/.
	[TestFixture]
	public sealed class TargetPrioMeasureTest
	{
		const string Bots = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string needle)
		{
			var n = 0;
			for (var i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = text.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
				n++;
			return n;
		}

		[Test]
		public void EveryPlannerVisitIsCountedOnceAndTheRowIsFlushedFromTheTick()
		{
			var state = Source(Bots + "Squads/States/StateBaseCA.cs");
			Assert.That(Count(state, "manager.TpVisitNote(owner, st, members?.Count ?? owner.Units.Count);"), Is.EqualTo(1));
			Assert.That(state.IndexOf("manager.TargetPrioPlan(", StringComparison.Ordinal), Is.LessThan(state.IndexOf("manager.TpVisitNote(", StringComparison.Ordinal)));

			var manager = Source(Bots + "SquadManagerBotModuleCA.cs");
			Assert.That(Count(manager, "TpVisitFlush();"), Is.EqualTo(1));

			var measure = Source(Bots + "SquadManagerBotModuleCA.TargetPrioMeasure.cs");
			Assert.That(measure, Does.Contain(".Str(\"topic\", \"tp_visit\")"));
			Assert.That(measure, Does.Contain("const int TpVisitPeriod = 250;"));
			Assert.That(Count(measure, "if (!DecisionLogOn)\n\t\t\t\treturn;"), Is.EqualTo(5), "every entry point that is not guarded by its caller stops when the decision sink is off");
			Assert.That(measure, Does.Contain(".Str(\"topic\", \"tp_kill\")"));
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.TargetPrio.cs"), Does.Contain("if (DecisionLogOn)\n\t\t\t\tTpKillScan(owner, st, purpose);"), "the kill scan runs before the prune of dead targets");
			Assert.That(Count(state, "manager.TpFirstAssign(st, target);"), Is.EqualTo(1));
			Assert.That(Count(Source(Bots + "Squads/States/GroundStatesCA.cs"), "owner.SquadManager.TpMicroNote("), Is.EqualTo(6), "pull-back, kite and focus: refused and granted each");
		}

		[Test]
		public void NoDecisionReadsTheWindowCountersAndTheAssignRowCarriesTheTypes()
		{
			var plan = Source(Bots + "SquadManagerBotModuleCA.TargetPrio.cs");
			foreach (var counter in new[] { "WinVisits", "WinShooters", "WinPlanned", "WinFree", "WinTargets", "WinNoTargetVisits", "WinNoVolley", "WinNotInBlock", "WinReleased", "WinMicroPull", "WinMicroKite", "WinMicroFocus", "WinMicroRefused", "FirstAssign" })
				Assert.That(Count(plan, counter), Is.EqualTo(1), counter + " is only declared in the planner file");

			Assert.That(plan, Does.Contain(".Str(\"shooter_type\", member.Info.Name)"));
			Assert.That(plan, Does.Contain(".Str(\"target_type\", target.Info.Name)"));
			Assert.That(plan, Does.Contain(".Int(\"target_hp_pct\", TpHpPct(target)));"));
			Assert.That(plan, Does.Contain("if (measure)\n\t\t\t\t\t\t\ttpHadVolley.Add(free[i]);"));
		}
	}
}
