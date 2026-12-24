#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// UNIT-PICK (RCA 50e7ce65 section 9): the roll's learned knobs ride the UnitRollTable override seam, and the no-unit outcome is split into
	// no_buildable (PickEmpty, one row) and none_affordable (PickNone, one row). Source pins read the copies under source/.
	[TestFixture]
	public sealed class UnitRollLearnPinTest
	{
		const string UnitBuilder = "mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs";
		const string DecisionLog = "mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.DecisionLog.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string needle)
		{
			var n = 0;
			for (var i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = text.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
				n++;
			return n;
		}

		[Test]
		public void TheLearnedRollKnobsAreReadBeforeThePoolIsBuilt()
		{
			var u = Source(UnitBuilder);
			Assert.That(Count(u, "ApplyLearnedRollKnobs();"), Is.EqualTo(1), "the one call site in ChooseRollUnit (the definition has no semicolon)");
			Assert.That(u.IndexOf("ApplyLearnedRollKnobs();", StringComparison.Ordinal), Is.LessThan(u.IndexOf("var items = new List<ActorInfo>();", StringComparison.Ordinal)));
			Assert.That(u, Does.Contain("const int RollKnobsPeriod = 250;"));
			Assert.That(u, Does.Contain("ResolveRollKnob(UnitRollTable.FloorKey, Info.UnitRollFloorPct, RollFloorMin, RollFloorMax);"));
			Assert.That(u, Does.Contain("RollParameters.Override(key, (int)Math.Clamp("));
			Assert.That(u, Does.Contain("RollParameters.ClearOverride(key);"));
			Assert.That(u, Does.Contain("UnitPickArbiter.Decide(fractions, biases, counterPcts, RollParameters.FloorPct, boosts, coreLift, RollDraw);"));
		}

		[Test]
		public void TheFamilyKnobsUseTheTablesOwnKeys()
		{
			var u = Source(UnitBuilder);
			// ALLOC-BOT-REUSE-01 site 2: the fraction keys are built once and read at every pass.
			Assert.That(u, Does.Contain("var key = UnitRollTable.FractionKey(unit.Key);\n\t\t\t\tknobs[i++] = (key, \"ub.roll.\" + key, unit.Value);"));
			Assert.That(u, Does.Contain("rollFractionKnobs ??= FractionKnobs();\n\t\t\tforeach (var (key, knob, prior) in rollFractionKnobs)\n\t\t\t\tResolveRollKnob(key, knob, prior, 0, UnitRollTable.MaxValue);"));
			Assert.That(Count(u, "UnitRollTable.FractionKey("), Is.EqualTo(1), "no second place builds the keys");
			Assert.That(u, Does.Contain("ResolveRollKnob(\"bias.\" + bias.Key, bias.Value, 0, UnitRollTable.MaxValue);"));
			Assert.That(u, Does.Contain("ResolveRollKnob(\"biaslate.\" + bias.Key, bias.Value, 0, UnitRollTable.MaxValue);"));
			Assert.That(u, Does.Contain("ResolveRollKnob(UnitRollTable.StrengthKey(profile.Key), profile.Value, 0, UnitRollTable.MaxValue);"));
			Assert.That(u, Does.Contain("=> ResolveRollKnob(key, \"ub.roll.\" + key, prior, min, max);"));
			Assert.That(u, Does.Contain("rollKnobs.TryResolvePermille(knob, out var permille)"));
		}

		[Test]
		public void TheUpgradeGateReadsItsLearnedFloorsOncePerPeriod()
		{
			var g = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.UpgradeGate.cs");
			Assert.That(g, Does.Contain("const int UpgradeGateKnobsPeriod = 250;"));
			Assert.That(g, Does.Contain("if (upgradeGateKnobsTick == int.MinValue || now - upgradeGateKnobsTick >= UpgradeGateKnobsPeriod)"));
			Assert.That(g, Does.Contain("upgradeGateKnobsTick = now;"));

			// the two Resolve calls sit inside the period guard, after it opens
			var guard = g.IndexOf("if (upgradeGateKnobsTick == int.MinValue", StringComparison.Ordinal);
			Assert.That(guard, Is.GreaterThan(0));
			Assert.That(g.IndexOf("RefineryLearn.Resolve(upgradeGateKnobs, \"ub.upg_cash_reserve\"", StringComparison.Ordinal), Is.GreaterThan(guard));
			Assert.That(g.IndexOf("RefineryLearn.Resolve(upgradeGateKnobs, \"ub.upg_army_floor\"", StringComparison.Ordinal), Is.GreaterThan(guard));
		}

		[Test]
		public void EachNoUnitOutcomeIsWrittenOnceAndUnderItsOwnName()
		{
			var u = Source(UnitBuilder);
			var log = Source(DecisionLog);

			// no_buildable: PickEmpty is the only writer of that row; it is called for the empty pool and for a config with no UnitsToBuild.
			Assert.That(Count(u, "PickEmpty(queue, skip.Count, "), Is.EqualTo(2));
			Assert.That(log, Does.Contain("NotePick(queue, \"no_buildable\", null, 0, refused, false);"));

			// none_affordable: PickNone is called only when the roll found nothing affordable, once per visit.
			Assert.That(Count(u, "PickNone(queue, skip.Count, held, batch);"), Is.EqualTo(1));
			Assert.That(u, Does.Contain("if (rollNoneAffordable)"));
			Assert.That(log, Does.Contain("NotePick(queue, \"none_affordable\", null, 0, refused, false);"));

			// the old label is gone from the roll path
			Assert.That(log, Does.Not.Contain("\"no_candidate\""));
			Assert.That(log, Does.Not.Contain("\"empty\""));
		}
	}
}
