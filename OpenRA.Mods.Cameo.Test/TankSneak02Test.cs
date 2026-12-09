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
	/// <summary>
	/// TANK-SNEAK-01 TS-2 (source pins; the pure rules are in TankSneak01Test): the switch and its row, the arming, the registration, the claim and move path (the
	/// director's context only), the fog-honest inputs, the learned knobs and the outcome rule (Unknown is never a 0).
	/// </summary>
	[TestFixture]
	public class TankSneak02Test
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
		public void TheSwitchIsOffInCodeArmedWithTheDirectorAndHasItsOwnRow()
		{
			Assert.That(AblationIds.TankSneak, Is.EqualTo("ts_tank_sneak"));
			Assert.That(RepoFile(Bots + "SquadManagerBotModuleCAInfo.TankSneak.cs"), Does.Contain("public readonly bool TankSneak = false;").And.Contain("public readonly int TankSneakBudget = 2000;"));
			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(Regex.Matches(yaml, @"\n\t\tTankSneak: true\n").Count, Is.EqualTo(Regex.Matches(yaml, @"\n\t\tPressureDirector: true\n").Count), "armed wherever the director is armed");
			Assert.That(RepoFile("tools/ai/increment_switches.yaml"), Does.Contain("  ts_tank_sneak: [pd_director]").And.Contain("      TankSneak: true"));

			var squad = RepoFile(Bots + "SquadManagerBotModuleCA.cs");
			Assert.That(squad, Does.Contain("TankSneakRegister();"));
			var play = RepoFile(Bots + "SquadManagerBotModuleCA.TankSneak.cs");
			Assert.That(play, Does.Contain("internal bool TankSneakOn => Info.TankSneak && !ablateTankSneak.Off(Player, AblationIds.TankSneak);"));
			Assert.That(play, Does.Contain("if (!Info.TankSneak)\n\t\t\t\treturn;"), "nothing registers with the switch off");
		}

		[Test]
		public void UnitsAreClaimedAndMovedOnlyThroughTheDirectorContext()
		{
			var play = RepoFile(Bots + "SquadManagerBotModuleCA.TankSneak.cs");
			Assert.That(play, Does.Not.Contain(".QueueOrder("), "no order of its own");
			Assert.That(play, Does.Not.Contain("RegisterNewSquad"));
			Assert.That(play, Does.Not.Contain("unitsHangingAroundTheBase"));
			Assert.That(play, Does.Contain("ctx.Claim(Id, PressureUnitCategory.Tank,"));
			Assert.That(play, Does.Contain("ctx.Release(Id, ids)"));
			Assert.That(play, Does.Contain("TankSneak.Demand(present, budget, cost, asked)"), "requested tanks count against the ask");
		}

		[Test]
		public void NothingHiddenIsRead()
		{
			var play = RepoFile(Bots + "SquadManagerBotModuleCA.TankSneak.cs");
			Assert.That(play, Does.Not.Contain("GetActorById"));
			Assert.That(play, Does.Not.Contain("World.Players"));
			Assert.That(play, Does.Not.Contain("ActorsHavingTrait"));
			Assert.That(play, Does.Not.Contain("ActorsWithTrait"));
			Assert.That(Regex.Matches(play, "HomeLocation").Count, Is.EqualTo(Regex.Matches(play, @"m\.Player\.HomeLocation").Count), "only the seat's own home is read");
			Assert.That(play, Does.Contain("m.Player.Shroud.IsExplored(s)"), "an unexplored start is judged by the seat's own shroud");
			Assert.That(play, Does.Contain("ctx.ObservedEconomy()").And.Contain("ctx.TryResolve("));
			Assert.That(play, Does.Contain("threatProviders.MergedThreatAt(cell)"), "the route and the abort read what the seat sees or remembers");
		}

		[Test]
		public void TheKnobsAreLearnedAndAnUnknownOutcomeIsNeverAZero()
		{
			var play = RepoFile(Bots + "SquadManagerBotModuleCA.TankSneak.cs");
			Assert.That(play, Does.Contain("RefineryLearn.Resolve(m.pressureKnobs, key, prior, min, max)"));
			Assert.That(play, Does.Contain("Knob(TankSneakBudgetKnob, m.Info.TankSneakBudget, 1200, 4000)"));
			Assert.That(play, Does.Contain("Knob(TankSneakLaunchDelayKnob, m.Info.TankSneakLaunchDelayTicks, 0, 900)"));
			Assert.That(play, Does.Contain("Knob(TankSneakAbortRatioKnob, m.Info.TankSneakAbortRatioPct, 10, 80)"));
			var reg = RepoFile("tools/ai/learnables.yaml");
			foreach (var row in new[] { "    ts.budget:\n", "    ts.launch_delay:\n", "    ts.abort_ratio:\n" })
				Assert.That(reg, Does.Contain(row));

			foreach (var knob in new[] { "ts.budget", "ts.launch_delay", "ts.abort_ratio" })
				Assert.That(play, Does.Contain("\"" + knob + "\""));

			// Every end path scores in ONE place: Unknown unless a kill was observed. A non-kill ending (timeout, all lost, retreat, no destination) is never a known zero.
			Assert.That(play, Does.Contain("payoff.Outcome = payoff.EnemyEconDamage > 0 ? PressureOutcome.Success : PressureOutcome.Unknown;"));
			Assert.That(Regex.Matches(play, @"payoff\.Outcome\s*=").Count, Is.EqualTo(1), "the outcome is set only in End");
			foreach (var reason in new[] { "form_timeout", "no_units", "no_destination", "all_lost", "retreated", "hunt_expired" })
				Assert.That(play, Does.Contain("\"" + reason + "\""), "end path " + reason);

			Assert.That(play, Does.Not.Contain("PressureOutcome.Failed").And.Not.Contain("PressureOutcome.Retreated").And.Not.Contain("PressureOutcome.Expired"), "no end path names a known outcome");

			// Kill credit (Leader ruling): only an OBSERVED destruction counts. The observed economy cannot tell a death from a capture, a sale, an ownership change or a lost view,
			// so nothing is credited and no call into the damage book exists; the payoff damage stays 0 and the outcome Unknown.
			Assert.That(play, Does.Not.Contain(".Credit("));
			Assert.That(play, Does.Not.Contain("EnemyEconDamage +="));
			Assert.That(play, Does.Not.Contain("lastVisible"), "no kill is inferred from a site leaving the list");
			Assert.That(RepoFile(Bots + "SquadManagerBotModuleCAInfo.TankSneak.cs"), Does.Not.Contain("TankSneakHarvesterValue"));
		}

		[Test]
		public void ARunningPlayIsTickedToItsEndEvenWithTheSwitchTurnedOff()
		{
			var play = RepoFile(Bots + "SquadManagerBotModuleCA.TankSneak.cs");
			Assert.That(play, Does.Contain("public bool Enabled => m.TankSneakOn || (stage != TankSneak.Stage.Idle && stage != TankSneak.Stage.Done);"));
			Assert.That(play, Does.Contain("if (stage != TankSneak.Stage.Idle || !m.TankSneakOn || m.TankSneakPickTank() == null)\n\t\t\t\t\treturn 0;"), "the start needs the switch");
		}

		[Test]
		public void TheHuntAndTheHeldListAllocateNothingPerCall()
		{
			// PERF RULE: the per-call lists are reused buffers; no iterator, no LINQ ordering, no new List in the stage code.
			var play = RepoFile(Bots + "SquadManagerBotModuleCA.TankSneak.cs");
			Assert.That(play, Does.Contain("readonly List<Actor> heldBuf = new();"));
			Assert.That(play, Does.Contain("var visible = visibleBuf;"));
			Assert.That(play, Does.Contain("var remembered = rememberedBuf;"));
			Assert.That(play, Does.Not.Contain("yield return"));
			Assert.That(play, Does.Not.Contain("Held().OrderBy"));
		}

		[Test]
		public void TheAbortInputIsDocumentedAsSeenOrRememberedThreat()
		{
			// The caller passes the merged threat grid (own shroud + threat memory); the doc says so, and the value is read only from the seat's own provider.
			Assert.That(RepoFile(Bots + "Squads/TankSneak.cs"), Does.Contain("the seat sees or remembers"));
		}

		[Test]
		public void NextStartAndTheObservedEconomyListAllocateNothingOfTheirOwn()
		{
			var play = RepoFile(Bots + "SquadManagerBotModuleCA.TankSneak.cs");
			Assert.That(play, Does.Not.Contain("new[] { true, false }"));
			var dir = RepoFile(Bots + "SquadManagerBotModuleCA.PressureDirector.cs");
			Assert.That(dir, Does.Contain("var sites = observedBuf;")).And.Not.Contain("new List<PressureSite>()");
		}
	}
}
