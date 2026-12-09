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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// PRESSURE-02 D0c (Fable R1, R4-R7 and the Haiku items): the floor yields to a live home threat, the split binds the play, the income is wired, the held
	/// squad has ONE authority, the launch side effects wait for the play to go underway, and the three shares are learned knobs.
	/// </summary>
	[TestFixture]
	public class PressureDirector03Test
	{
		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void TheFloorYieldsWhenProtectionNeedsTheWholeArmyAndStaysOtherwise()
		{
			// R1: a live home threat that needs the whole army leaves no floor.
			var yielded = MilitaryAllocation.Divide(20000, 20000, 9000, 25, 2000, 6000);
			Assert.That(yielded.Pressure, Is.EqualTo(0));
			Assert.That(yielded.Protection, Is.EqualTo(20000));
			Assert.That(yielded.Main, Is.EqualTo(0));
			Assert.That(yielded.Protection + yielded.Main + yielded.Pressure, Is.LessThanOrEqualTo(20000), "nothing is counted twice");

			Assert.That(MilitaryAllocation.Divide(5000, 30000, 0, 25, 2000, 6000).Pressure, Is.EqualTo(0), "a need above the army also yields");
			Assert.That(MilitaryAllocation.Divide(0, 800, 0, 25, 2000, 6000).Pressure, Is.EqualTo(0), "no army and a live threat: the floor does not fund a raid");

			// No home threat: the opening still funds the first play, and a need below the army keeps the floor (new-production credits, documented).
			Assert.That(MilitaryAllocation.Divide(0, 0, 0, 25, 2000, 6000).Pressure, Is.EqualTo(2000));
			Assert.That(MilitaryAllocation.Divide(20000, 19000, 9000, 25, 2000, 6000).Pressure, Is.EqualTo(2000));
		}

		[Test]
		public void TheIncomeIsCreditsPerMinuteOverTheWindow()
		{
			Assert.That(MilitaryAllocation.IncomePerMinute(300, 300), Is.EqualTo(1500));
			Assert.That(MilitaryAllocation.IncomePerMinute(0, 300), Is.EqualTo(0));
			Assert.That(MilitaryAllocation.IncomePerMinute(100, 0), Is.EqualTo(0), "an empty window is 0, not a division");
			Assert.That(MilitaryAllocation.IncomePerMinute(-50, 300), Is.EqualTo(0));
			Assert.That(MilitaryAllocation.IncomePerMinute(long.MaxValue / 2000, 1), Is.GreaterThan(0), "a huge delta stays an int");

			var dir = RepoFile(Bots + "SquadManagerBotModuleCA.PressureDirector.cs");
			Assert.That(dir, Does.Contain("PressureIncomeNow(now)"));
			Assert.That(dir, Does.Not.Contain("credits, 0, army"), "IncomeEstimate is wired, not a literal 0");
		}

		[Test]
		public void TheProtectionNeedIsTheObservedNetHomeThreatAndTheThreeSharesAreLearnedKnobs()
		{
			var dir = RepoFile(Bots + "SquadManagerBotModuleCA.PressureDirector.cs");
			Assert.That(dir, Does.Contain("urgency.StalemateHomeThreatValue - urgency.StalemateHomeDefenceValue"), "R4: need, not what the squads hold");
			Assert.That(dir, Does.Contain("MilitaryAllocation.Divide(army, protectionNeed,"));
			Assert.That(dir, Does.Not.Contain("protection += value"));
			foreach (var knob in new[] { "pd.budget_pct", "pd.budget_floor", "pd.main_reserve_pct" })
				Assert.That(dir, Does.Contain("\"" + knob + "\""));

			Assert.That(dir, Does.Contain("RefineryLearn.Resolve(pressureKnobs, PressureMainReserveKnob, Info.PressureMainReservePct, 20, 80)"));
			Assert.That(dir, Does.Contain("RefineryLearn.Resolve(pressureKnobs, PressureBudgetPctKnob, Info.PressureBudgetPct, 5, 60)"));
			Assert.That(dir, Does.Contain("RefineryLearn.Resolve(pressureKnobs, PressureBudgetFloorKnob, Info.PressureBudgetFloor, 500, 4000)"), "the floor bound minimum stays above 0");

			var reg = RepoFile("tools/ai/learnables.yaml");
			foreach (var row in new[] { "    pd.budget_pct:\n", "    pd.budget_floor:\n", "    pd.main_reserve_pct:\n" })
				Assert.That(reg, Does.Contain(row));

			Assert.That(reg, Does.Contain("bounds: min=500,max=4000,safety_floor=500,unit=credits"));

			var inc = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(inc, Does.Contain("  pd_director: capability"));
			Assert.That(inc, Does.Contain("  pd_director:").And.Contain("      PressureDirector: true"));
		}

		[Test]
		public void APlayCannotClaimMoreThanItsGrant()
		{
			var dir = RepoFile(Bots + "SquadManagerBotModuleCA.PressureDirector.cs");
			Assert.That(dir, Does.Contain("long room = m.pressureLedger.GrantOf(playId);"));
			Assert.That(dir, Does.Contain("room -= m.SquadValueOf(held);"), "what the play already holds counts against its grant");
			Assert.That(dir, Does.Contain("if (unitValue > room)"));
		}

		[Test]
		public void AHeldSquadHasOneAuthority()
		{
			// The one choke point: no state change takes a squad out of the hold.
			var machine = RepoFile(Bots + "Squads/StateMachineCA.cs");
			Assert.That(machine, Does.Contain("if (currentState is PressureHoldState && newState is not PressureHoldState)\n\t\t\t\treturn;"));
			Assert.That(RepoFile(Bots + "Squads/SquadCA.cs"), Does.Contain("internal bool PressureHeld => FuzzyStateMachine?.CurrentState is PressureHoldState;"));

			// The type-matching selectors skip it (RaidHarvRun, RetreatRally, DefendAlly, Stalemate, TeamLead, the open-guerrilla pick).
			Assert.That(RepoFile(Bots + "SquadManagerBotModuleCA.RaidHarvRun.cs"), Does.Contain("s.IsValid && !s.PressureHeld && (s.Type is SquadCAType.Guerrilla or SquadCAType.Harass)"));
			Assert.That(RepoFile(Bots + "SquadManagerBotModuleCA.RetreatRally.cs"), Does.Contain("RallyIsGroundType(SquadCA squad) => !squad.PressureHeld && (squad.Type == SquadCAType.Rush || squad.Type == SquadCAType.Guerrilla);"), "the type test is parenthesised: && binds tighter than ||, so a held guerrilla squad is not ground");
			Assert.That(RepoFile(Bots + "SquadManagerBotModuleCA.DefendAlly.cs"), Does.Contain("s.IsValid && !s.PressureHeld && s.Type is SquadCAType.Rush or SquadCAType.Guerrilla"));
			Assert.That(RepoFile(Bots + "SquadManagerBotModuleCA.Stalemate.cs"), Does.Contain("if (s.Type is SquadCAType.Rush or SquadCAType.Guerrilla)\n\t\t\t\t\tif (!s.PressureHeld)"), "the held test is nested so the pinned StalemateBreakerHotfix03Test type line stays whole");
			Assert.That(RepoFile(Bots + "SquadManagerBotModuleCA.TeamLead.cs"), Does.Contain("if (s.PressureHeld)\n\t\t\t\treturn true;"));
			Assert.That(RepoFile(Bots + "SquadManagerBotModuleCA.cs"), Does.Contain("s.Type == SquadCAType.Guerrilla && !s.PressureHeld).ToList();"), "a held squad is never an open guerrilla squad and takes no raider");
		}

		[Test]
		public void TheLaunchSideEffectsWaitForTheFirstMove()
		{
			var squads = RepoFile(Bots + "SquadManagerBotModuleCA.cs");
			Assert.That(squads, Does.Contain("SquadCA RegisterNewSquad(IBot bot, SquadCAType type, Actor target = null, bool noteLaunch = true)"));
			Assert.That(squads, Does.Contain("void NoteSquadLaunch(SquadCA ret)"));

			var dir = RepoFile(Bots + "SquadManagerBotModuleCA.PressureDirector.cs");
			Assert.That(dir, Does.Contain("RegisterNewSquad(m.pressureBot, SquadCAType.Guerrilla, null, false)"), "R6: claim registers without the launch count and the M13 wave");
			Assert.That(dir, Does.Contain("if (m.pressureLaunched.Add(playId))\n\t\t\t\t\tm.NoteSquadLaunch(m.pressureSquads[playId]);"), "noted once, at the first move");
		}

		[Test]
		public void TheWaveLaunchGateReadsTheMainShareOnlyWhileAGrantIsHeld()
		{
			Assert.That(MilitaryAllocation.WaveValue(10000, 6000), Is.EqualTo(6000), "the wave counts the main share, not the pool the budget also counts");
			Assert.That(MilitaryAllocation.WaveValue(4000, 6000), Is.EqualTo(4000), "never more than the pool");
			Assert.That(MilitaryAllocation.WaveValue(4000, -10), Is.EqualTo(0));

			var wave = RepoFile(Bots + "SquadManagerBotModuleCA.WaveMin.cs");
			Assert.That(wave, Does.Contain("value = PressureWaveValue(value);"));
			Assert.That(wave.IndexOf("value = PressureWaveValue(value);", StringComparison.Ordinal), Is.LessThan(wave.IndexOf("TeamLeadLaunchPool(unitsHangingAroundTheBase.Count, value)", StringComparison.Ordinal)));
			var dir = RepoFile(Bots + "SquadManagerBotModuleCA.PressureDirector.cs");
			Assert.That(dir, Does.Contain("PressureDirectorOn && pressureLedger.Held > 0 ? MilitaryAllocation.WaveValue(poolValue, pressureSplit.WaveMain) : poolValue"), "no grant held (or no play) = the pool unchanged");
		}

		[Test]
		public void TheFloorIsNotAClaimOnIdleUnitsSoTheWaveGateDoesNotCountIt()
		{
			// Haiku FIX: pool 3000, no need, reserve 1500, floor 2000. The floor is new production, so the wave keeps the unit-backed remainder only.
			var s = MilitaryAllocation.Divide(3000, 0, 1500, 25, 2000, 6000);
			Assert.That(s.Pressure, Is.EqualTo(2000), "the floor binds");
			Assert.That(s.Main, Is.EqualTo(1000));
			Assert.That(s.WaveMain, Is.EqualTo(2250), "3000 less the 750 unit-backed share, not less the 2000 floor");
			Assert.That(MilitaryAllocation.WaveValue(3000, s.WaveMain), Is.GreaterThanOrEqualTo(2000), "the wave is not held below its bar by the floor");

			// With no floor in play the two agree; with protection the wave never counts the protected value.
			var plain = MilitaryAllocation.Divide(20000, 6000, 9000, 25, 0, 6000);
			Assert.That(plain.WaveMain, Is.EqualTo(plain.Main));
			Assert.That(plain.WaveMain, Is.LessThanOrEqualTo(20000 - plain.Protection));
			Assert.That(MilitaryAllocation.Divide(20000, 20000, 9000, 25, 2000, 6000).WaveMain, Is.EqualTo(0), "protection needs it all");
		}

		[Test]
		public void TheFastSquadReactionSkipsAHeldSquad()
		{
			var squads = RepoFile(Bots + "SquadManagerBotModuleCA.cs");
			Assert.That(squads, Does.Contain("foreach (var sq in Squads.Where(s => (s.Type == SquadCAType.Guerrilla || s.Type == SquadCAType.Harass) && s.IsValid && !s.PressureHeld).ToList())"));
		}
	}
}
