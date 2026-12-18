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
	// AIR-BOMBER-DAMAGE-01 (ROLES item 1): with the bomber_damage_targets switch on, the strike target is the damage-profile pick:
	// weapon damage against the target's armour, times its value (learned rank 352), over the route risk (learned rank 353). No type
	// names and no tag list in the scoring. Row off = the tag-priority pick.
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

			Assert.That(doc, Does.Contain("var target = owner.SquadManager.BomberDamageTargetsOn ? FindBomberTargetByDamage(owner) : FindBomberTarget(owner);"), "the switch picks the scorer; off = the tag pick");
		}

		[Test]
		public void TheScoreIsWeaponDamageAgainstArmourTimesValueOverRouteRisk()
		{
			var body = DamageBody();

			Assert.That(body, Does.Contain("BotUnitProfiles.Get(ruleset, leader.Info, true)"), "the bomber's weapons from the cached profile");
			Assert.That(body, Does.Contain("BotUnitProfiles.Get(ruleset, c.Info, true).Armor"), "the target's armour from its profile");
			Assert.That(body, Does.Contain("damage += w.DamagePerTick * (armour == null ? 100 : w.Versus.GetValueOrDefault(armour, 100)) / 100.0;"), "the Versus row, as the combat predictor reads it");
			Assert.That(body, Does.Contain("var value = squadManager.BomberTargetValue(c) * valueWeight;"), "value times the learned weight 352");
			Assert.That(body, Does.Contain("var score = damage * value / (1.0 + risk);"), "damage x value over route risk");
			Assert.That(body, Does.Contain("squadManager.BomberRouteThreatAt(owner.World.Map.CellContaining(c.CenterPosition)) * riskWeight"), "route risk from the threat map at the target cell, times the learned weight 353");
		}

		[Test]
		public void TheScoringHasNoTypeNamesNoTagListAndKeepsTheSafetyGates()
		{
			var body = DamageBody();

			Assert.That(body, Does.Not.Contain("TagsOf"), "no tag list in the damage pick");
			Assert.That(body, Does.Not.Contain("PriorityTags"));
			Assert.That(body, Does.Not.Contain("\"Conyard\"").And.Not.Contain("\"Refinery\"").And.Not.Contain("\"Powr\""), "no type names");
			Assert.That(body, Does.Contain("NearToPosSafelyAircraft(owner, c.CenterPosition)"), "the AA veto is kept");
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
