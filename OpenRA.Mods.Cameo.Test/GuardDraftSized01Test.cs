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
	// TEAM-REPUSH-01 (row guard_draft_sized_01; 6v6 of 2026-12-22: 838 of 1,159 new units went into the home guard, the team's free army stayed at 0-7 units).
	// The rule is tested directly; the hook, the arm, the switch row and the registry row by pins.
	[TestFixture]
	public sealed class GuardDraftSized01Test
	{
		const string Ca = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static readonly int[] Pool = { 500, 500, 500, 500, 500, 500, 500, 500 };

		[Test]
		public void TheDraftStopsWhenTheGuardCoversTheNeedTimesTheMargin()
		{
			// Need 1,000 at 150 percent = 1,500: three units of 500, five stay free.
			Assert.That(GuardDraftCA.Units(Pool, 0, 0, 1000, 150, 3), Is.EqualTo(3));
			Assert.That(GuardDraftCA.Units(Pool, 0, 0, 1000, 400, 3), Is.EqualTo(8), "the largest margin, 4,000: the whole pool of eight");
			Assert.That(GuardDraftCA.Units(Pool, 0, 0, 100000, 150, 3), Is.EqualTo(8), "a need above the pool takes all of it, as before");
			Assert.That(GuardDraftCA.Units(Pool, 0, 0, 1000, 20, 0), Is.EqualTo(2), "the margin is clamped to 100 percent: never below the need");
		}

		[Test]
		public void ACoveringGuardTakesNobodyAndIsRefilledOnlyBelowTheNeed()
		{
			Assert.That(GuardDraftCA.Units(Pool, 1500, 3, 1000, 150, 3), Is.EqualTo(0), "filled to the margin");
			Assert.That(GuardDraftCA.Units(Pool, 1000, 3, 1000, 150, 3), Is.EqualTo(0), "between need and need x margin: no refill, so no take and leave in turns");
			Assert.That(GuardDraftCA.Units(Pool, 900, 3, 1000, 150, 3), Is.EqualTo(2), "below the need: back to the margin (900 + 2 x 500 >= 1,500)");
		}

		[Test]
		public void AnUnknownNeedStillFillsTheGuardFloor()
		{
			Assert.That(GuardDraftCA.Units(Pool, 0, 0, 0, 150, 3), Is.EqualTo(3), "value 0 never means nobody");
			Assert.That(GuardDraftCA.Units(Pool, 0, 0, -5, 150, 3), Is.EqualTo(3));
			Assert.That(GuardDraftCA.Units(Pool, 700, 2, 0, 150, 3), Is.EqualTo(1));
			Assert.That(GuardDraftCA.Units(Pool, 2000, 4, 0, 150, 3), Is.EqualTo(0));
			Assert.That(GuardDraftCA.Units(new[] { 5000, 100 }, 0, 0, 1000, 150, 3), Is.EqualTo(2), "one strong unit covers the value, the floor still wants a second");
			Assert.That(GuardDraftCA.Units(Array.Empty<int>(), 0, 0, 1000, 150, 3), Is.EqualTo(0));
		}

		[Test]
		public void AnAllyAnswerIsCappedAfterTheMarginBecauseItCarriesTheAllysOwnArmyValue()
		{
			var cap = GuardDraftCA.TargetCap(true, 8000);
			Assert.That(cap, Is.EqualTo(4000), "half of what the seat could field");
			Assert.That(GuardDraftCA.TargetCap(false, 8000), Is.EqualTo(-1), "an own threat or request has no cap");
			Assert.That(GuardDraftCA.Need(20000, cap), Is.EqualTo(4000));
			Assert.That(GuardDraftCA.Need(3000, cap), Is.EqualTo(3000));
			Assert.That(GuardDraftCA.Need(20000, -1), Is.EqualTo(20000), "taken as carried");
			Assert.That(GuardDraftCA.Need(-1, -1), Is.EqualTo(0));

			// Workhorse F3: the cap is on the target, so the margin cannot lift it. Pool 8 x 1,000, ally value 20,000: 4 units, not 6 (150 percent) and not 8 (400 percent).
			var pool = new[] { 1000, 1000, 1000, 1000, 1000, 1000, 1000, 1000 };
			Assert.That(GuardDraftCA.Units(pool, 0, 0, GuardDraftCA.Need(20000, cap), 150, 3, cap), Is.EqualTo(4));
			Assert.That(GuardDraftCA.Units(pool, 0, 0, GuardDraftCA.Need(20000, cap), 400, 3, cap), Is.EqualTo(4));
			Assert.That(GuardDraftCA.Units(pool, 4000, 4, GuardDraftCA.Need(20000, GuardDraftCA.TargetCap(true, 12000)), 150, 3, GuardDraftCA.TargetCap(true, 12000)), Is.EqualTo(2), "the cap is half of guard plus pool: 6,000");
			Assert.That(GuardDraftCA.Units(pool, 4000, 4, GuardDraftCA.Need(20000, 4000), 150, 3, 4000), Is.EqualTo(0), "at the cap nothing more is taken, pass after pass");
		}

		[Test]
		public void APredictedAttackIsEveryGroupInTheWindow()
		{
			// Workhorse F2: three groups of 3,000 in a column; the selected group alone would fill the guard to 4,500 against 9,000.
			Assert.That(GuardDraftCA.ThreatCarried(3000, 9000), Is.EqualTo(9000));
			Assert.That(GuardDraftCA.ThreatCarried(3000, 0), Is.EqualTo(3000), "never below the selected group");
			Assert.That(GuardDraftCA.ThreatCarried(-1, 0), Is.EqualTo(0));

			var part = Source(Ca + "SquadManagerBotModuleCA.GuardDraft.cs");
			Assert.That(part, Does.Contain("if (t.EtaTicks <= Info.PrepositionMaxEtaTicks)\n\t\t\t\t\t\t\t\tgroups += t.Value;"), "no minimum value: the tail of a column is small groups");
			Assert.That(part, Does.Contain("carried = GuardDraftCA.ThreatCarried(threat.Value.Value, groups);"));
		}

		[Test]
		public void TheHookSitsBeforeTheDraftLoopAndTheFullDraftCasesStay()
		{
			var manager = Source(Ca + "SquadManagerBotModuleCA.cs");
			Assert.That(manager, Does.Contain("\t\t\ttoDraft = GuardDraftSized(channel, threat, request, protectSq, draftable, toDraft, emergency);\n\t\t\tprotectSq ??= RegisterNewSquad(bot, SquadCAType.Protection);\n\t\t\tfor (var i = 0; i < toDraft; i++)"));
			Assert.That(Regex.Matches(manager, Regex.Escape("GuardDraftSized(")).Count, Is.EqualTo(1), "one call site");

			var part = Source(Ca + "SquadManagerBotModuleCA.GuardDraft.cs");
			Assert.That(part, Does.Contain("public readonly bool GuardDraftSized = false;"), "off in code");
			Assert.That(part, Does.Contain("bool GuardDraftSizedOn => Info.GuardDraftSized && DefendArbiterOn && !ablateGuardDraft.Off(Player, AblationIds.GuardDraftSized01);"));
			Assert.That(part, Does.Contain("if (!GuardDraftSizedOn || toDraft <= 0)\n\t\t\t\treturn toDraft;"), "off = the old draft");
			Assert.That(part, Does.Contain("var full = CoreUnderAttackNow || (guard != null && ReferenceEquals(guard, m13ResponseSquad));"));
			Assert.That(part, Does.Not.Contain("&& atBase").And.Not.Contain("atBase ||"), "the rally inside the base radius decides nothing, on no channel");
			Assert.That(part, Does.Contain("var sized = full ? toDraft : GuardDraftCA.Units(guardDraftValues, held, guardUnits, need, margin, Info.GuardDraftMinUnits, cap);"));
			Assert.That(part, Does.Contain("RefineryLearn.Resolve(guardDraftKnobs, GuardDraftCA.MarginKnob, Info.GuardDraftMarginPercent, GuardDraftCA.MinMargin, GuardDraftCA.MaxMargin)"), "the margin is learned");
			Assert.That(part, Does.Not.Contain("IsAlliedWith").And.Not.Contain("RelationshipWith"), "nothing of another player is read here");
		}

		[Test]
		public void ArmedInTheSixGenericManagersWithItsSwitchAndRegistryRow()
		{
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), @"\n\t\tPushReinforce: true\n\t\tGuardDraftSized: true\n").Count, Is.EqualTo(6), "the six generic squad managers; Classic has none");
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), "GuardDraftSized").Count, Is.EqualTo(6));

			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(switches, Does.Contain("\n  guard_draft_sized_01: []  #"));
			Assert.That(switches, Does.Contain("\n  guard_draft_sized_01: restraint  #"));
			Assert.That(Regex.IsMatch(switches, @"\n  guard_draft_sized_01: +#[^\n]*\n    SquadManagerBotModuleCA:\n      GuardDraftSized: true\n"), Is.True);
			Assert.That(AblationIds.GuardDraftSized01, Is.EqualTo("guard_draft_sized_01"));

			var registry = Source("packaging/learnables.yaml");
			Assert.That(registry, Does.Contain("\n    guard.draft_margin_pct:\n        rank: 522\n"));
			Assert.That(registry, Does.Contain("        knob: GuardDraftMarginPercent\n        bounds: min=100,max=400,safety_floor=100,unit=percent\n        prior: 150\n"));
			Assert.That(GuardDraftCA.MarginKnob, Is.EqualTo("guard.draft_margin_pct"));
		}
	}
}
