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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// HARV-SAFE-01 (row harv_safe_01; PT1217_USER_VS_BOT_01 section 7 row 6; Orchestrator scope 12-18). Pure maths of HarvSafeCA plus source pins of the glue.
	[TestFixture]
	public sealed class HarvSafe01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheLostRebuildValueHalvesEveryWindow()
		{
			Assert.That(HarvSafeCA.DecayedLoss(1600, 0, 1500), Is.EqualTo(1600));
			Assert.That(HarvSafeCA.DecayedLoss(1600, 1499, 1500), Is.EqualTo(1600));
			Assert.That(HarvSafeCA.DecayedLoss(1600, 1500, 1500), Is.EqualTo(800));
			Assert.That(HarvSafeCA.DecayedLoss(1600, 4500, 1500), Is.EqualTo(200));
			Assert.That(HarvSafeCA.DecayedLoss(1600, 1500 * 70, 1500), Is.EqualTo(0), "decays to nothing (decay-or-exit)");
			Assert.That(HarvSafeCA.DecayedLoss(0, 10, 1500), Is.EqualTo(0));
		}

		[Test]
		public void AFieldIsUnsafeWhileAttackedThreatenedOrCostlierThanItHolds()
		{
			var value = HarvSafeCA.FieldValue(10, 250);
			Assert.That(value, Is.EqualTo(2500));
			Assert.That(HarvSafeCA.Unsafe(false, 0, 0, value), Is.False, "quiet field");
			Assert.That(HarvSafeCA.Unsafe(true, 0, 0, value), Is.True, "an own harvester was attacked there in the window");
			Assert.That(HarvSafeCA.Unsafe(false, 300, 0, value), Is.True, "remembered enemy strength (threat map)");
			Assert.That(HarvSafeCA.Unsafe(false, 0, 1670, value), Is.False, "one lost harvester, the field still holds more");
			Assert.That(HarvSafeCA.Unsafe(false, 0, 3340, value), Is.True, "two lost harvesters cost more than the field holds");
		}

		[Test]
		public void TheRebuildCostComesOffTheAttraction()
		{
			Assert.That(HarvSafeCA.LossCells(0, 20, 5000), Is.EqualTo(0));
			Assert.That(HarvSafeCA.LossCells(1250, 20, 5000), Is.EqualTo(5), "a quarter of the value = a quarter of the cells");
			Assert.That(HarvSafeCA.LossCells(9000, 20, 5000), Is.EqualTo(20), "never more than all the cells");
			Assert.That(HarvSafeCA.LossCells(100, 20, 0), Is.EqualTo(20), "an unvalued field with a loss counts all its cells");
		}

		[Test]
		public void AnUnsafeFieldGivesUpItsHarvesters()
		{
			Assert.That(HarvSafeCA.Lack(3, 2, true), Is.EqualTo(-2));
			Assert.That(HarvSafeCA.Lack(-5, 2, true), Is.EqualTo(-5), "an existing larger surplus stays");
			Assert.That(HarvSafeCA.Lack(3, 0, true), Is.EqualTo(3), "no own harvester there: nothing to push");
			Assert.That(HarvSafeCA.Lack(3, 2, false), Is.EqualTo(3));
		}

		[Test]
		public void StampsAndRetreatsAreBounded()
		{
			Assert.That(HarvSafeCA.FreshStamp(false, 0, 100), Is.True);
			Assert.That(HarvSafeCA.FreshStamp(true, 200, 100), Is.False, "still in the window: no second evacuation");
			Assert.That(HarvSafeCA.FreshStamp(true, 100, 100), Is.True, "the window ended");

			Assert.That(HarvSafeCA.RetreatDue(false, 0, 5), Is.True);
			Assert.That(HarvSafeCA.RetreatDue(true, 100, 129), Is.False);
			Assert.That(HarvSafeCA.RetreatDue(true, 100, 130), Is.True);
			Assert.That(AblationIds.HarvSafe01, Is.EqualTo("harv_safe_01"));
		}

		[Test]
		public void TheGlueIsWired()
		{
			var module = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.cs");
			Assert.That(module, Does.Contain("if (HarvSafeOn)\n\t\t\t{\n\t\t\t\tHarvSafeRespond(bot, self, e);\n\t\t\t\treturn;\n\t\t\t}"), "the attack response");
			Assert.That(module, Does.Contain("respondToAttackCooldown = 30;\n\t\t\tRetreatToDock(bot, self, dockClientManager);"), "row off: the old response, same order");
			Assert.That(module, Does.Contain("if (HarvSafeOn)\n\t\t\t\ttargets = HarvSafeTargets(targets);"), "idle harvesters prefer safe fields");
			Assert.That(module, Does.Contain("if (!saturated && !unsafeField && baseIndice.ResourceCellsCount > 0 && attraction > 0 && lackHarvs > 0)"));
			Assert.That(module, Does.Contain("effectiveLack = HarvSafeCA.Lack(effectiveLack, baseIndice.PlayerHarvetserCount, true);"), "the low-effect scan pushes them off");

			var glue = Source("mods/CA/Traits/BotModules/HarvesterBotModuleCA.HarvSafe01.cs");
			Assert.That(glue, Does.Contain("if (safe.Count > 0)\n\t\t\t\treturn safe;"), "the safe fields when there are any");
			Assert.That(glue, Does.Contain("return RebuyHoldOn() ? Array.Empty<CPos>() : targets;"), "never stranded: all fields when none is safe, except during a HARV-LOSS-01 rebuy hold (trucks hold at the dock)");
			Assert.That(glue, Does.Contain("var threat = threatProviders.MergedThreatAt(center, window);"), "the threat map, aged by the window");
			Assert.That(glue, Does.Contain("if (e.DamageState == DamageState.Dead)"));
		}
	}
}
