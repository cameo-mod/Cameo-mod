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
			Assert.That(Count(measure, "if (!DecisionLogOn)\n\t\t\t\treturn;"), Is.EqualTo(4), "the entry points without a guard of their own on the first line stop when the decision sink is off (TpFirstAssign folds it into its first test)");
			Assert.That(measure, Does.Contain("if (!DecisionLogOn || st.FirstAssign.ContainsKey(target.ActorID))"));
			Assert.That(measure, Does.Contain(".Str(\"topic\", \"tp_kill\")"));
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.TargetPrio.cs"), Does.Contain("if (DecisionLogOn)\n\t\t\t\tTpKillScan(owner, st, purpose);"), "the kill scan runs before the prune of dead targets");
			Assert.That(Count(state, "manager.TpFirstAssign(st, target);"), Is.EqualTo(1));
			Assert.That(Count(Source(Bots + "Squads/States/GroundStatesCA.cs"), "owner.SquadManager.TpMicroNote("), Is.EqualTo(6), "pull-back, kite and focus: refused and granted each");
		}

		[Test]
		public void TheKillRowReadsOnlyWhatTheSeatSawAndIsBounded()
		{
			var measure = Source(Bots + "SquadManagerBotModuleCA.TargetPrioMeasure.cs");
			Assert.That(measure, Does.Contain("if (!Player.Shroud.IsVisible(rec.LastCell) || !rec.Target.IsDead)"), "visibility is tested first: a death under fog is never read");
			Assert.That(measure, Does.Contain(".Bool(\"truth_label\", true)"), "an explicit DEV truth label, no decision reads it");
			Assert.That(measure, Does.Contain(".Int(\"seen_age_ticks\", seenAge)"));
			Assert.That(measure, Does.Contain("if (seenAge > TpKillSeenTicks)"), "a target that left sight before it died gets no row");
			Assert.That(measure, Does.Contain("rec.LastSeenTick = World.WorldTick;"));
			Assert.That(measure, Does.Contain("const int TpKillTracked = 64;"));
			Assert.That(measure, Does.Contain("const int TpKillRowsPerVisit = 8;"));
			Assert.That(measure, Does.Contain("if (rec.Shooters == 0)"), "a target nobody is ordered on any more is retired");

			var scan = measure[measure.IndexOf("void TpKillScan(", StringComparison.Ordinal)..measure.IndexOf("void TpKillSeen(", StringComparison.Ordinal)];
			Assert.That(Count(scan, "foreach (var kv in st.Ordered)"), Is.EqualTo(1), "one pass over the ordered members, no nested scan");
			Assert.That(scan, Does.Not.Contain("foreach (var other in st.Ordered)"));
			Assert.That(measure, Does.Contain("if (!TpStates.TryGetValue(owner, out var st))"), "the micro counter never creates the planner's state");
		}

		[Test]
		public void NoDecisionReadsTheWindowCountersAndTheAssignRowCarriesTheTypes()
		{
			var plan = Source(Bots + "SquadManagerBotModuleCA.TargetPrio.cs");
			foreach (var counter in new[] { "WinVisits", "WinShooters", "WinPlanned", "WinFree", "WinTargets", "WinNoTargetVisits", "WinNoVolley", "WinNotInBlock", "WinReleased", "WinMicroPull", "WinMicroKite", "WinMicroFocus", "WinMicroRefused", "WinKillDropped", "WinKillUnseen", "FirstAssign" })
				Assert.That(Count(plan, counter), Is.EqualTo(1), counter + " is only declared in the planner file");

			Assert.That(plan, Does.Contain(".Str(\"shooter_type\", member.Info.Name)"));
			Assert.That(plan, Does.Contain(".Str(\"target_type\", target.Info.Name)"));
			Assert.That(plan, Does.Contain(".Int(\"target_hp_pct\", TpHpPct(target)));"));
			Assert.That(plan, Does.Contain("if (measure)\n\t\t\t\t\t\t\ttpHadVolley.Add(free[i]);"));
		}
	}
}
