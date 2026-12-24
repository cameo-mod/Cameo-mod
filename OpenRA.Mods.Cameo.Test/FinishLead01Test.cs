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
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// FINISH-LEAD-01 (row finish_lead_01; FINISH_LEAD_01_FINDINGS ae70b146 steps 1-3): far ahead, the leader drops four waits between waves.
	// The rule is tested directly; the four hooks, the arm, the switch row and the registry row by pins.
	[TestFixture]
	public sealed class FinishLead01Test
	{
		const string Ca = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheLeadNeedsKnownNumbersAndTheLearnedRatio()
		{
			Assert.That(FinishLeadCA.Holds(true, true, true, 30000, 6000, 4000, 300), Is.True, "30,000 against 10,000 at 300 percent");
			Assert.That(FinishLeadCA.Holds(true, true, true, 29999, 6000, 4000, 300), Is.False, "the defence counts with the army");
			Assert.That(FinishLeadCA.Holds(false, true, true, 30000, 6000, 4000, 300), Is.False, "no scan yet");
			Assert.That(FinishLeadCA.Holds(true, false, true, 30000, 6000, 4000, 300), Is.False, "no army snapshot");
			Assert.That(FinishLeadCA.Holds(true, true, false, 30000, 6000, 4000, 300), Is.False, "no enemy fact");
			Assert.That(FinishLeadCA.Holds(true, true, true, 30000, 0, 0, 300), Is.False, "an enemy nobody has seen is not a beaten enemy");
			Assert.That(FinishLeadCA.Holds(true, true, true, 14000, 6000, 4000, 100), Is.False, "the ratio is clamped to 150 percent");
			Assert.That(FinishLeadCA.Holds(true, true, true, 15000, 6000, 4000, 100), Is.True);
			Assert.That(FinishLeadCA.Holds(true, true, true, 80000, 6000, 4000, 5000), Is.True, "and to 800 percent");
		}

		[Test]
		public void TheFourWaitsAreDroppedOnlyUnderTheLead()
		{
			Assert.That(FinishLeadCA.GatherMinTicks(true, 300), Is.EqualTo(0));
			Assert.That(FinishLeadCA.GatherMinTicks(false, 300), Is.EqualTo(300));

			Assert.That(FinishLeadCA.SyncWaited(true, 1, 1), Is.EqualTo(0), "a lone seat does not wait for itself");
			Assert.That(FinishLeadCA.SyncWaited(true, 2, 1), Is.EqualTo(1), "a team of two still starts together");
			Assert.That(FinishLeadCA.SyncWaited(false, 1, 1), Is.EqualTo(1));

			// Sol's case: the last squad report was a full wave, but one orderable unit stands at the rally now. The live group fails WAVE-MIN, so the seat is still waited for.
			Assert.That(FinishLeadCA.SyncWaited(WaveMinCA.Passes(1, 900, 8, 6000), 1, 1), Is.EqualTo(1), "a thin live group never drops the wait, whatever the lead");
			Assert.That(FinishLeadCA.SyncWaited(WaveMinCA.Passes(9, 7000, 8, 6000), 1, 1), Is.EqualTo(0), "control: a full live wave of a lone seat goes");

			Assert.That(FinishLeadCA.CancelTick(true, "no_squads", 4000, 9000), Is.EqualTo(4000), "an older pause keeps running, no new one starts");
			Assert.That(FinishLeadCA.CancelTick(true, "no_squads", -1, 9000), Is.EqualTo(-1));
			Assert.That(FinishLeadCA.CancelTick(true, "no_progress", 4000, 9000), Is.EqualTo(9000), "every other cancel pauses as before");
			Assert.That(FinishLeadCA.CancelTick(false, "no_squads", 4000, 9000), Is.EqualTo(9000));
		}

		[Test]
		public void TheHooksSitAtTheFourWaitsAndNowhereElse()
		{
			var lead = Source(Ca + "SquadManagerBotModuleCA.TeamLead.cs");
			Assert.That(lead, Does.Contain("if (TeamLeadCA.PushDue(now, order.IssueTick, FinishLeadGatherMin(order, now), Info.TeamLeadGatherMaxTicks, committed, arrived, Info.TeamLeadArrivePercent)\n\t\t\t\t&& !TeamLeadPushHeld(order, now))"),
				"the arrive share and the push bar still decide");
			Assert.That(lead, Does.Contain("\t\t\t\tvar pauseSince = team.LastCancelTick;\n\t\t\t\torder.Cancelled = true;\n"));
			Assert.That(lead, Does.Contain("\t\t\t\tif (cancel == \"no_squads\")\n\t\t\t\t\tteam.LastCancelTick = FinishLeadCA.CancelTick(FinishLeadDrops(order, now, FinishLeadCA.NoPause, \"no_pause\"), cancel, pauseSince, team.LastCancelTick);\n"));
			Assert.That(lead, Does.Contain("TeamLeadCA.PincerPushDue(now, order.IssueTick, Info.TeamLeadGatherMinTicks, Info.TeamLeadPincerGatherMaxTicks"), "an order that already is a pincer keeps its gather");

			var sync = Source(Ca + "SquadManagerBotModuleCA.TeamPushSync.cs");
			Assert.That(sync, Does.Contain("if (waited > 0 && seats.Count <= 1)\n\t\t\t\twaited = FinishLeadCA.SyncWaited(ArmyWaveMinGroup(units, value) && FinishLeadDrops("), "the exact live units and value of the barrier, before the lead");
			var hook = sync.IndexOf("waited = FinishLeadCA.SyncWaited(ArmyWaveMinGroup(units, value) && FinishLeadDrops(order, now, FinishLeadCA.SyncSolo, \"sync_solo\"), seats.Count, waited);", StringComparison.Ordinal);
			Assert.That(hook, Is.GreaterThan(0));
			Assert.That(hook, Is.LessThan(sync.IndexOf("var verdict = TeamPushSyncCA.Decide(now, order.SyncDeadline, waited, strong);", StringComparison.Ordinal)), "the live group is tested before the lead is asked, and the bars still decide");

			var pincer = Source(Ca + "SquadManagerBotModuleCA.PincerPush.cs");
			Assert.That(pincer, Does.Contain("\t\t\tif (FinishLeadDrops(order, now, FinishLeadCA.NoPincer, \"no_pincer\"))\n\t\t\t\treturn false;\n\n\t\t\tvar (units, value) = order.ArrivedTotals();"));

			var drops = Regex.Matches(lead + sync + pincer, Regex.Escape("FinishLeadDrops(")).Count;
			Assert.That(drops, Is.EqualTo(3), "three callers here, the fourth in the part file");
		}

		[Test]
		public void TheLeadIsReadFromTheAheadScanAndIsOffInCode()
		{
			var part = Source(Ca + "SquadManagerBotModuleCA.FinishLead.cs");
			Assert.That(part, Does.Contain("public readonly bool FinishLead = false;"), "off in code");
			Assert.That(part, Does.Contain("bool FinishLeadOn => Info.FinishLead && !ablateFinishLead.Off(Player, AblationIds.FinishLead01);"));
			Assert.That(part, Does.Contain("if (!FinishLeadOn || now < Info.ArmyAheadStartTick)\n\t\t\t\treturn false;\n\n\t\t\tAheadScan(now);"), "off = no scan, no read");
			Assert.That(part, Does.Contain("FinishLeadCA.Holds(v.Scanned, v.ArmyKnown, v.FactsKnown, v.OwnArmy, v.EnemyArmy, v.EnemyDefence, FinishLeadRatio()) && !AheadBehind(v, Info.ArmyAheadResumePercent);"), "no lead while the exchange is lost");
			Assert.That(part, Does.Contain("RefineryLearn.Resolve(finishLeadKnobs, FinishLeadCA.RatioKnob, Info.FinishLeadRatioPercent, FinishLeadCA.MinRatio, FinishLeadCA.MaxRatio)"), "the ratio is learned");
			Assert.That(part, Does.Contain("if (!FinishLeadHolds(now))\n\t\t\t\treturn false;").And.Not.Contain("AllIn"), "the lead makes the order all-in itself (ArmyAheadArmyPercent), so no exemption");
			Assert.That(part, Does.Contain("ArmyWaveMinGroup(units, value) && FinishLeadDrops(order, now, FinishLeadCA.GatherMin, \"gather_min\")"), "nothing below WAVE-MIN leaves early");
			Assert.That(part, Does.Not.Contain("World.").And.Not.Contain("RelationshipWith").And.Not.Contain("WaveMinBars"), "no actor, no player and no bar of its own is read here");
		}

		[Test]
		public void ArmedInTheSixGenericManagersWithItsSwitchAndRegistryRow()
		{
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), @"\n\t\tGuardDraftSized: true\n\t\tDefendEnough: true\n\t\tFinishLead: true\n").Count, Is.EqualTo(6), "the six generic squad managers; Classic has none");
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), "FinishLead").Count, Is.EqualTo(6));

			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(switches, Does.Contain("\n  finish_lead_01: []  #"));
			Assert.That(switches, Does.Contain("\n  finish_lead_01: capability  #"));
			Assert.That(Regex.IsMatch(switches, @"\n  finish_lead_01: +#[^\n]*\n    SquadManagerBotModuleCA:\n      FinishLead: true\n"), Is.True);
			Assert.That(AblationIds.FinishLead01, Is.EqualTo("finish_lead_01"));

			var registry = Source("packaging/learnables.yaml");
			Assert.That(registry, Does.Contain("\n    finish.lead_ratio_pct:\n        rank: 519\n"));
			Assert.That(registry, Does.Contain("        knob: FinishLeadRatioPercent\n        bounds: min=150,max=800,safety_floor=150,unit=percent\n        prior: 300\n"));
			Assert.That(FinishLeadCA.RatioKnob, Is.EqualTo("finish.lead_ratio_pct"));
		}
	}
}
