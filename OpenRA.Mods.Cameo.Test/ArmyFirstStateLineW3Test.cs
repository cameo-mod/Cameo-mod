#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// W3 (fb47b0da, Leader): the army_first state line reported has_unit_producer=false and army_units=0 all game next to a
	// barracks and a weapons factory. Two causes: (1) the state dump also reads the disabled ArmyFirstBotModule@af02 instance,
	// which is never ticked, so it prints its defaults under the same module id; (2) armyUnits was only counted when
	// MinArmyUnitsBeforeBuildings > 0, which is 0 on every instance. The fix skips the state line of a disabled instance and
	// counts armyUnits on every scan. The hold rule is unchanged: ArmyCountHolds still needs minArmy > 0.
	[TestFixture]
	public class ArmyFirstStateLineW3Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(System.AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Module() => Source("mods/Cameo/Traits/BotModules/ArmyFirstBotModule.cs");

		static string Method(string text, string signature)
		{
			var start = text.IndexOf(signature, System.StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "method not found: " + signature);
			var open = text.IndexOf('{', start);
			var depth = 0;
			for (var i = open; i < text.Length; i++)
			{
				if (text[i] == '{')
					depth++;
				else if (text[i] == '}' && --depth == 0)
					return text.Substring(start, i - start + 1);
			}

			Assert.Fail("unterminated method: " + signature);
			return null;
		}

		[Test]
		public void DisabledInstanceWritesNoStateLine()
		{
			var describe = Method(Module(), "public void DescribeState(IBotDecisionSink sink, int tick)");
			Assert.That(describe, Does.Match(@"if\s*\(\s*!sink\.Enabled\s*\|\|\s*IsTraitDisabled\s*\)\s*return;"));
			Assert.That(describe, Does.Contain("BotDecisionLine.Begin(\"state\""));
		}

		[Test]
		public void ArmyUnitsIsCountedOnEveryScanNotOnlyWhenTheGateIsOn()
		{
			var tick = Method(Module(), "void IBotTick.BotTick(IBot bot)");
			Assert.That(tick, Does.Match(@"\n\t\t\tarmyUnits = world\.ActorsHavingTrait<AttackBase>\(\)"),
				"armyUnits must be assigned at method level, not inside an if");
			Assert.That(Regex.IsMatch(tick, @"if\s*\(\s*info\.MinArmyUnitsBeforeBuildings\s*>\s*0\s*\)\s*armyUnits"), Is.False,
				"the count must not depend on MinArmyUnitsBeforeBuildings");
		}

		[Test]
		public void ArmyCountHoldStaysOffWhileTheGateIsOff()
		{
			// The DAWN hold is unchanged: with minArmy 0 (gate off) an army count of 0 never holds a building.
			Assert.That(ArmyFirstEval.ArmyCountHolds(true, 11800, 0, 0, 2000), Is.False);
			Assert.That(ArmyFirstEval.ArmyCountHolds(true, 11800, 0, 14, 2000), Is.True);
			Assert.That(ArmyFirstEval.ArmyCountHolds(false, 11800, 0, 14, 2000), Is.False);
		}
	}
}
