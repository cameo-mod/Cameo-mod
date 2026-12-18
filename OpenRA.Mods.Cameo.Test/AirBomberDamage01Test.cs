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

namespace OpenRA.Mods.Cameo.Test
{
	// AIR-BOMBER-DAMAGE-01 (ROLES item 1, rework for Fable F1-F4): with the bomber_damage_targets switch on, the strike target is the
	// damage-profile pick: the combat predictor's DamagePerTickAgainst (F1), times the target's value to the learned exponent (rank 352,
	// F3), over a saturating threat share scaled by the learned weight (rank 353, F3). Repicks are throttled and cached (F2). A null
	// damage pick falls back to the tag pick (F4). No type names and no tag list in the scoring. Row off = the tag-priority pick.
	[TestFixture]
	public sealed class AirBomberDamage01Test
	{
		const string Doctrine = "mods/CA/Traits/BotModules/Squads/States/AirDoctrineStatesCA.cs";
		const string Part = "mods/CA/Traits/BotModules/SquadManagerBotModuleCA.BomberDamage.cs";
		const string InfoPart = "mods/CA/Traits/BotModules/SquadManagerBotModuleCAInfo.BomberDamage.cs";
		const string Ablation = "mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.BomberDamage.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static int Count(string text, string needle) => text.Split(needle).Length - 1;

		static string DamageBody()
		{
			var doc = Source(Doctrine);
			var start = doc.IndexOf("static Actor FindBomberTargetByDamage", StringComparison.Ordinal);
			var end = doc.IndexOf("// Tag-priority targets", start, StringComparison.Ordinal);

			Assert.That(start, Is.GreaterThan(0));
			Assert.That(end, Is.GreaterThan(start));
			return doc.Substring(start, end - start);
		}

		[Test]
		public void TheStrikeTargetIsTheDamageProfilePickOnlyWhenTheSwitchIsOn()
		{
			var doc = Source(Doctrine);

			Assert.That(doc, Does.Contain("if (owner.SquadManager.BomberDamageTargetsOn)"), "the switch picks the damage pick; off = the tag pick");
			Assert.That(doc, Does.Contain("target = FindBomberTarget(owner);"), "row off = the tag-priority pick, unchanged");
		}

		[Test]
		public void TheRepickIsThrottledAndCachedAndFallsBackToTheTagPick()
		{
			var doc = Source(Doctrine);

			Assert.That(doc, Does.Contain("const int BomberRepickTicks = 25;"), "F2: a perf budget constant for the repick interval");
			Assert.That(doc, Does.Contain("if (now >= nextRepickTick || (pickedTarget != null && (pickedTarget.IsDead || !pickedTarget.IsInWorld)))"), "F2: re-pick on the interval, or early only when the cached target dies or leaves the world");
			Assert.That(doc, Does.Contain("pickedTarget = FindBomberTargetByDamage(owner) ?? FindBomberTarget(owner);"), "F4: a null damage pick falls back to the tag pick");
			Assert.That(doc, Does.Contain("nextRepickTick = now + BomberRepickTicks;"));
		}

		[Test]
		public void TheScoreIsTheCombatPredictorDamageTimesValueOverThreatShare()
		{
			var doc = Source(Doctrine);
			var body = DamageBody();

			Assert.That(body, Does.Contain("var bomber = BotUnitProfiles.Get(ruleset, leader.Info, true);"), "the bomber's cached profile");
			Assert.That(body, Does.Contain("bomber.DamagePerTickAgainst(BotUnitProfiles.Get(ruleset, c.Info, true), true)"), "F1: the same call TargetPrio uses, not a copied Versus loop");
			Assert.That(body, Does.Not.Contain("GetValueOrDefault(armour"), "F1: no hand-copied Versus loop");
			Assert.That(body, Does.Contain("var valueExponent = squadManager.BomberValueWeightPermille / 1000.0;"), "F3: the learned rank 352 is the value exponent");
			Assert.That(body, Does.Contain("System.Math.Pow(value, valueExponent)"), "F3: the value weight changes the winner (not a constant factor)");
			Assert.That(body, Does.Contain("var threatShare = threat / (double)groupValue;"), "F3: the AA share is the threat over the group own value (no fixed scale)");
			Assert.That(body, Does.Contain("var groupValue = System.Math.Max(1, owner.Units.Sum(u => squadManager.BomberTargetValue(u.Actor)));"), "the group own value, in unit value units");
			Assert.That(doc, Does.Not.Contain("BomberThreatScale"), "no fixed scale constant: the AA risk is normalised by the group own value");
			Assert.That(body, Does.Contain("var score = damage * System.Math.Pow(value, valueExponent) / (1.0 + riskWeight * threatShare);"), "F3: damage x value^w352 over (1 + w353 x threat share)");
			Assert.That(body, Does.Contain("squadManager.BomberRouteThreatAt(owner.World.Map.CellContaining(c.CenterPosition))"), "route risk from the threat map at the target cell");
		}

		[Test]
		public void TheCheapTermsRunForEveryCandidateAndTheAaVetoRunsInScoreOrder()
		{
			var body = DamageBody();

			Assert.That(body, Does.Contain("scored.Sort("), "F2: candidates sorted by score, descending");
			Assert.That(body, Does.Contain("b.Score.CompareTo(a.Score)"), "F2: descending score order");
			Assert.That(body, Does.Contain("if (!NearToPosSafelyAircraft(owner, s.Target.CenterPosition))"), "F2: the AA veto runs in score order, until one passes");
			Assert.That(body, Does.Not.Contain("if (!NearToPosSafelyAircraft(owner, c.CenterPosition))"), "F2: the per-candidate circle scan is gone");
		}

		[Test]
		public void TheScoringHasNoTypeNamesNoTagListAndKeepsTheSafetyGates()
		{
			var body = DamageBody();

			Assert.That(body, Does.Not.Contain("TagsOf"), "no tag list in the damage pick");
			Assert.That(body, Does.Not.Contain("PriorityTags"));
			Assert.That(body, Does.Not.Contain("\"Conyard\"").And.Not.Contain("\"Refinery\"").And.Not.Contain("\"Powr\""), "no type names");
			Assert.That(body, Does.Contain("NearToPosSafelyAircraft(owner, s.Target.CenterPosition)"), "the AA veto is kept");
			Assert.That(body, Does.Contain("!squadManager.IsAirSquadTargetType(c, owner) || !c.IsTargetableBy(leader)"), "the target gates are kept");
		}

		[Test]
		public void TheWeightsAreLearnedAndTheRowIsOffByDefault()
		{
			var info = Source(InfoPart);
			var part = Source(Part);
			var ids = Source(Ablation);

			Assert.That(info, Does.Contain("public readonly bool BomberDamageTargetsOn = false;"), "off by default until armed in ai.yaml");
			Assert.That(info, Does.Contain("public readonly int BomberValueWeightPermille = 1000;"), "prior 1000");
			Assert.That(info, Does.Contain("public readonly int BomberAaRiskWeightPermille = 1000;"), "prior 1000");
			Assert.That(part, Does.Contain("public const string BomberValueWeightKnob = \"air.bomber_value_weight_permille\";"), "rank 352 key");
			Assert.That(part, Does.Contain("public const string BomberAaRiskWeightKnob = \"air.bomber_aa_risk_weight_permille\";"), "rank 353 key");
			Assert.That(part, Does.Contain("internal bool BomberDamageTargetsOn => Info.BomberDamageTargetsOn && !ablateBomberDamage.Off(Player, AblationIds.BomberDamageTargets);"));
			Assert.That(ids, Does.Contain("public const string BomberDamageTargets = \"bomber_damage_targets\";"));
		}

		[Test]
		public void TheSwitchIsArmedInEverySixGenericBlock()
		{
			var ai = Fixture("mcv_deploy_ai.yaml");

			Assert.That(Count(ai, "BomberDamageTargetsOn: true"), Is.EqualTo(6), "the bomber_damage_targets row arms the six generic personality blocks");
		}
	}
}
