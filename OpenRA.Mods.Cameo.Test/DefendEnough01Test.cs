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
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	// SMART-R3 (row defend_enough_01): one learned percent sizes every defence answer. The sums are tested directly; the wiring, the arm and the registry row by pins.
	[TestFixture]
	public sealed class DefendEnough01Test
	{
		const string Ca = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[TestCase(100, 150, 1500)]
		[TestCase(150, 150, 1500)]
		[TestCase(300, 300, 3000)]
		public void PartlySeenYardHitAlsoProtectsP1(int learned, int used, int need)
		{
			Assert.That(DefendArbiterCA.Own(true, 1000, 1500), Is.EqualTo(DefendPriority.P1OwnThreat));
			Assert.That(DefendHitCA.Used(learned, 150), Is.EqualTo(used));
			Assert.That(DefendArbiterCA.Need(1000, 0, used), Is.EqualTo(need));
		}

		[Test]
		public void ZeroDeficitCoreHitsShareOnePoolTopUpPerInterval()
		{
			var hits = new DefendHitCA.Window();
			Assert.That(hits.TopUp(7, 10, 50, true, true), Is.False);
			Assert.That(hits.TopUp(8, 11, 50, true, true), Is.False);
			Assert.That(hits.TopUp(7, 12, 50, false, true), Is.False);
			Assert.That(hits.TopUp(7, 13, 50, true, false), Is.False);
			Assert.That(hits.TopUp(7, 14, 50, true, true), Is.True);
			Assert.That(hits.TopUp(8, 29, 50, true, true), Is.False);
			Assert.That(hits.TopUp(8, 64, 50, true, true), Is.True);
			Assert.That(hits.TopUp(8, 114, 50, true, true), Is.False);
		}

		[Test]
		public void WithoutALearnedValueTheAnswerIsTodays()
		{
			var margin = RefineryLearn.Resolve(null, SquadManagerBotModuleCA.DefendRatioKnob, 150, SquadManagerBotModuleCA.MinDefendRatio, SquadManagerBotModuleCA.MaxDefendRatio);
			Assert.That(margin, Is.EqualTo(150));
			Assert.That(DefendArbiterCA.Need(2000, 500, margin), Is.EqualTo(DefendArbiterCA.Need(2000, 500, 150)));
			Assert.That(DefendArbiterCA.Need(2000, 0, SquadManagerBotModuleCA.MinDefendRatio), Is.GreaterThanOrEqualTo(2000), "never less than the attack itself");
		}

		[Test]
		public void AHiddenAttackerIsAnsweredWithoutThePercent()
		{
			Assert.That(DefendArbiterCA.BlindDraft(20, 3), Is.EqualTo(3));

			var wiring = Source(Ca + "SquadManagerBotModuleCA.Pipeline02.cs");
			var blind = wiring.IndexOf("DefendArbiterCA.BlindDraft(draftable.Count, Info.ArbiterBlindDraftUnits)", StringComparison.Ordinal);
			var need = wiring.IndexOf("margin = DefendMargin(realHit, out learnedPct);", StringComparison.Ordinal);
			Assert.That(blind, Is.GreaterThan(0));
			Assert.That(need, Is.GreaterThan(blind), "the percent is read only in the branch with a seen attack");
		}

		[Test]
		public void EveryUserReadsTheOneFunction()
		{
			foreach (var file in new[] { "Pipeline02", "V07Defend", "GuardLend" })
			{
				var source = Source(Ca + "SquadManagerBotModuleCA." + file + ".cs");
				Assert.That(source, Does.Contain("DefendMargin("), file);
				Assert.That(source, Does.Not.Contain("Info.ArbiterDefendMarginPercent"), file);
			}

			Assert.That(Source(Ca + "SquadManagerBotModuleCA.GuardLendWhy.cs"), Does.Not.Contain("Info.ArbiterDefendMarginPercent"));

			var part = Source(Ca + "SquadManagerBotModuleCA.DefendEnough.cs");
			Assert.That(part, Does.Contain("public readonly bool DefendEnough = false;"), "off in code");
			Assert.That(part, Does.Contain("if (!DefendEnoughOn)\n\t\t\t\treturn Info.ArbiterDefendMarginPercent;"), "off = the fixed percent");
			Assert.That(part, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid DefendEnoughRow("), "the row is DEV only");
		}

		// Asking the learned table is the training evidence that a decision used the percent, so exactly the three decisions ask, each once, and no log row does.
		[Test]
		public void OnlyADecisionAsksForThePercentALogRowNeverDoes()
		{
			foreach (var file in new[] { "Pipeline02", "V07Defend", "GuardLend" })
				Assert.That(Regex.Matches(Source(Ca + "SquadManagerBotModuleCA." + file + ".cs"), @"\bDefendMargin\(").Count, Is.EqualTo(1), file);

			var why = Source(Ca + "SquadManagerBotModuleCA.GuardLendWhy.cs");
			Assert.That(why, Does.Not.Contain("DefendMargin()"));
			Assert.That(Regex.Matches(why, @"\bDefendMarginOfLastDecision\(\)").Count, Is.EqualTo(2));

			var own = Source(Ca + "SquadManagerBotModuleCA.Pipeline02.cs");
			Assert.That(own, Does.Contain("var margin = -1;"), "a hidden attacker leaves the percent unset");
			Assert.That(own, Does.Contain("DefendEnoughRow(at, priority, attack, defence, learnedPct, margin, need, got, fromPool, fromSquads);"));

			var part = Source(Ca + "SquadManagerBotModuleCA.DefendEnough.cs");
			Assert.That(Regex.Matches(part, @"RefineryLearn\.Resolve\(").Count, Is.EqualTo(1));
			Assert.That(Regex.Matches(part, @"\bDefendMargin\(").Count, Is.EqualTo(3), "two overloads and one forwarding call");
			Assert.That(part, Does.Contain(".Int(\"margin_pct\", marginPct)"));
		}

		[Test]
		public void ArmedInTheSixGenericManagersWithItsSwitchAndRegistryRow()
		{
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), @"\n\t\tDefendEnough: true\n").Count, Is.EqualTo(6), "the six generic squad managers; Classic has none");

			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(switches, Does.Contain("\n  defend_enough_01: []  #"));
			Assert.That(switches, Does.Contain("\n  defend_enough_01: restraint  #"));
			Assert.That(Regex.IsMatch(switches, @"\n  defend_enough_01: +#[^\n]*\n    SquadManagerBotModuleCA:\n      DefendEnough: true\n"), Is.True);
			Assert.That(AblationIds.DefendEnough01, Is.EqualTo("defend_enough_01"));

			var registry = Source("packaging/learnables.yaml");
			Assert.That(registry, Does.Contain("\n    defend.ratio_pct:\n        rank: 591\n"));
			Assert.That(registry, Does.Contain("        knob: ArbiterDefendMarginPercent\n        bounds: min=100,max=300,safety_floor=100,unit=percent\n        prior: 150\n"));
			Assert.That(SquadManagerBotModuleCA.DefendRatioKnob, Is.EqualTo("defend.ratio_pct"));
		}
	}
}
