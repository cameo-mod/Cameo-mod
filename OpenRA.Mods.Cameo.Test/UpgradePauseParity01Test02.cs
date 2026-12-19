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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// PROD-FIX-02 C (research 13 R13-02; Orchestrator 12-14: "Fix by capability parity, not by queue label. Proof test: equivalent paid items in Upgrades vs
	// BuildingAddons under the same non-cap pause"; row upg_pause_parity_01). The decision of the upgrade service is replayed from its pure parts, in the
	// order the service runs them (the per-item parity hold, then the chooser with the label hold); the wiring is pinned in source.
	[TestFixture]
	public sealed class UpgradePauseParity01Test02
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// The armed label list (mods/cameo/ai/ai.yaml): BuildingAddons is not on it.
		static readonly string[] ArmedThroughPause = { "Upgrades", "Research", "Addons", "Promotions" };

		static bool Starts(string queueLabel, int cost, bool mobileUnit, bool pauseVote, bool parity)
		{
			var heldByPause = !parity && UpgradeServiceCA.HeldByPause(pauseVote, ArmedThroughPause.Contains(queueLabel));
			if (parity && UpgradePauseParityCA.HeldByPause(pauseVote, cost, mobileUnit))
				return false;

			var items = new[] { new UpgradeServiceCA.Candidate("item", cost, 1) };
			return UpgradeServiceCA.Choose(items, new HashSet<string>(), heldByPause) == 0;
		}

		[Test]
		public void EquivalentPaidItemsInUpgradesAndBuildingAddonsGetTheSameVerdictUnderTheSamePause()
		{
			// the gap R13-02 found: with the label list the same paid plug is held on BuildingAddons and advances on Upgrades
			Assert.That(Starts("Upgrades", 1500, false, pauseVote: true, parity: false), Is.True);
			Assert.That(Starts("BuildingAddons", 1500, false, pauseVote: true, parity: false), Is.False, "parity off: the label decides, as before");

			// parity: what the item is decides, so both queues agree
			foreach (var pause in new[] { true, false })
				Assert.That(Starts("BuildingAddons", 1500, false, pause, true), Is.EqualTo(Starts("Upgrades", 1500, false, pause, true)), "pause " + pause);

			Assert.That(Starts("BuildingAddons", 1500, false, pauseVote: true, parity: true), Is.True);
		}

		[Test]
		public void APaidMobileUnitStillWaitsForThePauseOnEveryQueue()
		{
			foreach (var label in new[] { "Upgrades", "BuildingAddons", "Addons" })
			{
				Assert.That(Starts(label, 800, true, pauseVote: true, parity: true), Is.False, label);
				Assert.That(Starts(label, 800, true, pauseVote: false, parity: true), Is.True, label + " without a vote");
				Assert.That(Starts(label, 0, true, pauseVote: true, parity: true), Is.True, label + " free items never wait");
			}
		}

		[Test]
		public void TheRuleHasNoQueueLabel()
		{
			Assert.That(UpgradePauseParityCA.HeldByPause(true, 1500, true), Is.True);
			Assert.That(UpgradePauseParityCA.HeldByPause(true, 1500, false), Is.False);
			Assert.That(UpgradePauseParityCA.HeldByPause(true, 0, true), Is.False);
			Assert.That(UpgradePauseParityCA.HeldByPause(false, 1500, true), Is.False);
			var parameters = typeof(UpgradePauseParityCA).GetMethod(nameof(UpgradePauseParityCA.HeldByPause)).GetParameters();
			Assert.That(parameters.Select(p => p.ParameterType), Is.EqualTo(new[] { typeof(bool), typeof(int), typeof(bool) }), "no string label goes in");
		}

		[Test]
		public void TheWiringIsBehindTheRow()
		{
			var unit = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(unit, Does.Contain("var heldByPause = !parityOn && UpgradeServiceCA.HeldByPause(paused, ServedThroughPause(category));"));
			Assert.That(unit, Does.Contain("if (parityOn && UpgradePauseParityCA.HeldByPause(paused, itemCost, ProducesMobileUnit(item)))\n#if CAMEO_DEV_LOGGING\n\t\t\t\t\t\t\t{\n\t\t\t\t\t\t\t\tobservation?.Reject(ServiceVeto.Pause);\n#endif\n\t\t\t\t\t\t\t\tcontinue;\n#if CAMEO_DEV_LOGGING\n\t\t\t\t\t\t\t}\n#endif"));
			Assert.That(unit, Does.Contain("var paused = requestPause.Any(rp => rp.IsTraitEnabled() && rp.PauseUnitProduction && rp is not IBotItemAwareUnitCap);"), "a non-cap pause only");

			var glue = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.UpgradePauseParity.cs");
			Assert.That(glue, Does.Contain("!ablateUpgradePauseParity.Off(player, AblationIds.UpgradePauseParity01)"));
			Assert.That(glue, Does.Contain("item.HasTraitInfo<MobileInfo>() || item.HasTraitInfo<AircraftInfo>()"));
			Assert.That(AblationIds.UpgradePauseParity01, Is.EqualTo("upg_pause_parity_01"));

			Assert.That(new UnitBuilderBotModuleCAInfo().UpgradePauseParity, Is.False, "off in code");
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tUpgradeServiceThroughPause: Upgrades, Research, Addons, Promotions\n"));
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tUpgradePauseParity: true\n"));
		}
	}
}
