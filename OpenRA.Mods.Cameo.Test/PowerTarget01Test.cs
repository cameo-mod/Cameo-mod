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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	// POWER-TARGET-01 (SMART-B4 second half; row power_target_01). The verdict and the shifted knob are tested directly; the world wiring, the arm and the frozen key by pins.
	[TestFixture]
	public sealed class PowerTarget01Test
	{
		const string Bots = "mods/CA/Traits/BotModules/";

		sealed class Knobs : IBotLearnedKnobs
		{
			public int Factor;

			public bool TryResolvePermille(string knob, out int permille)
			{
				permille = Factor;
				return knob == PowerTargetCA.WeightKnob;
			}
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// powered defence value, generator value, weight, preferred
		[TestCase(6000, 1500, 0, false, TestName = "weight 0: never, as before this row")]
		[TestCase(0, 1500, 4000, false, TestName = "no power-drawing defence seen")]
		[TestCase(6000, 0, 4000, false, TestName = "no power plant seen: nothing to prefer")]
		[TestCase(1500, 1500, 1000, true, TestName = "weight 1000: equal value is enough")]
		[TestCase(1499, 1500, 1000, false, TestName = "weight 1000: one short")]
		[TestCase(750, 1500, 2000, true, TestName = "weight 2000: half the value is enough")]
		[TestCase(3000, 1500, 500, true, TestName = "weight 500: twice the value is needed")]
		[TestCase(2999, 1500, 500, false, TestName = "weight 500: one short")]
		public void PowerPlantsArePreferredWhenTheSeenDefencesOutweighThem(long defences, long generators, int weight, bool preferred)
		{
			Assert.That(PowerTargetCA.Prefer(defences, generators, weight), Is.EqualTo(preferred));
		}

		[Test]
		public void ANearerTargetLosesToAFartherPowerPlant()
		{
			var candidates = new List<(string Name, int Distance, bool Plant)> { ("barracks", 5, false), ("plant", 30, true), ("farPlant", 40, true) };
			Assert.That(candidates.MinBy(c => c.Distance).Name, Is.EqualTo("barracks"), "the pick before: the nearest of all");

			var plants = PowerTargetCA.PlantsOnly(candidates, c => c.Plant);
			Assert.That(plants.MinBy(c => c.Distance).Name, Is.EqualTo("plant"), "the nearest plant wins over the nearer barracks");
			Assert.That(candidates, Has.Count.EqualTo(3), "the input list is never modified");

			var none = new List<(string Name, int Distance, bool Plant)> { ("barracks", 5, false), ("tank", 9, false) };
			Assert.That(PowerTargetCA.PlantsOnly(none, c => c.Plant), Is.SameAs(none), "no plant among them: the pick as before");
		}

		[Test]
		public void OnlyGroundAttackSquads()
		{
			foreach (var type in new[] { SquadCAType.Rush, SquadCAType.Guerrilla, SquadCAType.Artillery, SquadCAType.Support, SquadCAType.FireSupport })
				Assert.That(PowerTargetCA.Applies(type), Is.True, type.ToString());

			foreach (var type in new[] { SquadCAType.Air, SquadCAType.Fighter, SquadCAType.Gunship, SquadCAType.Bomber, SquadCAType.Naval, SquadCAType.Protection, SquadCAType.Harass, SquadCAType.Stealth })
				Assert.That(PowerTargetCA.Applies(type), Is.False, type.ToString());
		}

		// multiplier (0 = no learned value), prior, weight
		[TestCase(0, 0, 0, TestName = "nothing learned: the prior, 0")]
		[TestCase(1000, 0, 0, TestName = "multiplier 1000: the prior, 0")]
		[TestCase(1250, 0, 250, TestName = "multiplier 1250: weight 250")]
		[TestCase(2000, 0, 1000, TestName = "multiplier 2000: weight 1000")]
		[TestCase(500, 0, 0, TestName = "below 1000: the floor")]
		[TestCase(6000, 0, 4000, TestName = "the safety cap")]
		[TestCase(2000, 500, 2000, TestName = "a later prior of 500 doubles with the shift: 1500 x 2 - 1000")]
		public void APriorOfZeroCanBeLearnedUpward(int factor, int prior, int weight)
		{
			var knobs = factor == 0 ? null : new Knobs { Factor = factor };
			Assert.That(RefineryLearn.ResolveShifted(knobs, PowerTargetCA.WeightKnob, prior, PowerTargetCA.Shift, PowerTargetCA.MinWeight, PowerTargetCA.MaxWeight),
				Is.EqualTo(weight));
		}

		[Test]
		public void TheWiring()
		{
			var part = Source(Bots + "SquadManagerBotModuleCA.PowerTarget.cs");
			var module = Source(Bots + "SquadManagerBotModuleCA.cs");
			Assert.That(module, Does.Contain("return owner == null ? candidates : BotTargetTags.PreferTagged(candidates, owner.PriorityTags, tagsOf);"), "the tag order is as before");
			Assert.That(Regex.Matches(module, @"visible = PowerTargetsOnly\(visible, owner, a => a\.Info, a => a\.Owner\);").Count, Is.EqualTo(3), "the three visible picks");
			Assert.That(module, Does.Contain("attackerValue));\n\n\t\t\tcandidates = PowerTargetsOnly(candidates, owner, fa => fa.Info, fa => fa.Owner);"), "the remembered pick, after its risk gate");
			Assert.That(module, Does.Contain("units.RemoveAll(u => !PassesRiskGate(u.Location, attackerValue));\n\t\t\tvar visible = units.Where(IsNotHiddenUnit).ToList();\n\t\t\tvisible = PowerTargetsOnly("), "after the risk gate");
			Assert.That(module, Does.Contain("candidates = PreferSquadTargets(candidates, owner, TagsOf);\n\t\t\treturn candidates.ClosestToIgnoringPath(sourceActor);"), "the radius pick never ignores the enemy in front");
			Assert.That(part, Does.Contain("if (owner == null || candidates.Count < 2 || !PowerTargetOn || !PowerTargetCA.Applies(owner.Type) || !PowerTargetPreferred())\n\t\t\t\treturn candidates;"),
				"off, another squad kind or no verdict: the same list");
			Assert.That(part, Does.Contain("(enemy == null || ownerOf(c) == enemy) && PowerTargetKind(infoOf(c)).Generator"), "only the counted enemy's plants");
			Assert.That(part, Does.Contain("if (enemy == null || seen.Owner == enemy)").And.Contain(": ghost.Owner == enemy))"), "one enemy in both halves of the count");
			Assert.That(part, Does.Contain("RefineryLearn.ResolveShifted(powerTargetKnobs, PowerTargetCA.WeightKnob, Info.PowerTargetWeightPermille,"));
			Assert.That(part.IndexOf("if (weight > 0)", StringComparison.Ordinal), Is.InRange(0, part.IndexOf("VisibleOfCandidates(", StringComparison.Ordinal)), "weight 0: no scan");
			Assert.That(part, Does.Contain("VisibleOfCandidates(EnemyCandidates(enemy))"), "only what is seen now");
			Assert.That(part, Does.Contain("ghost.IsValid && ghost.Visible && !ghost.Hidden"), "or remembered as a frozen ghost");
			Assert.That(part, Does.Not.Contain("World.Actors").And.Not.Contain("ActorsWithTrait"), "no scan of the whole world");
			Assert.That(part, Does.Contain("draws |= power.Amount < 0;"), "what draws power is read from the rules, not from a list");
			Assert.That(part.IndexOf("#if CAMEO_DEV_LOGGING", StringComparison.Ordinal), Is.InRange(0, part.IndexOf("decisionHub.Decisions.Commit", StringComparison.Ordinal)), "the row is DEV only");

			Assert.That(PowerTargetCA.WeightKnob, Is.EqualTo("target.power_weight_permille"));
			Assert.That(AblationIds.PowerTarget01, Is.EqualTo("power_target_01"));
			Assert.That(new SquadManagerBotModuleCAInfo().PowerTargets, Is.False, "code default off");
			Assert.That(new SquadManagerBotModuleCAInfo().PowerTargetWeightPermille, Is.EqualTo(0), "start 0 = the behaviour before this row");

			var ai = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(ai, @"\n\t\tPowerTargets: true\n").Count, Is.EqualTo(6), "the six generic personalities");
			Assert.That(ai, Does.Not.Contain("PowerTargetWeightPermille"), "no yaml start weight without a ruling");

			var registry = Source("packaging/learnables.yaml");
			var row = registry[registry.IndexOf("    target.power_weight_permille:\n", StringComparison.Ordinal)..];
			row = row[..row.IndexOf("\n    ahead.defence_won_kill_value:", StringComparison.Ordinal)];
			Assert.That(row, Does.Contain("rank: 510\n").And.Contain("prior: 0\n").And.Contain("shift: 1000\n").And.Contain("switch: power_target_01\n")
				.And.Contain("state: frozen_until_training_gate\n"));
		}
	}
}
