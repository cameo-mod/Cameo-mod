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
	// C1 slice 2 (design 02 section 3.1): the six learned rows and their reader. Source pins: the switch is off in code, the six points go through the
	// learned-knob seam (TeamLeadRaiderKnob) with the Info prior, and no code constant is a production value.
	[TestFixture]
	public sealed class C1ContestRamp02Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheSwitchIsOffInCodeWithTheRegisteredPriorsInInfo()
		{
			var info = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCAInfo.ContestRamp.cs");
			Assert.That(info, Does.Contain("public readonly bool ContestOrder = false;"), "C1 slice 2 ships off in code");
			Assert.That(info, Does.Contain("public readonly int ContestT1Ticks = 2850;"));
			Assert.That(info, Does.Contain("public readonly int ContestT2Ticks = 4500;"));
			Assert.That(info, Does.Contain("public readonly int ContestT3Ticks = 6750;"));
			Assert.That(info, Does.Contain("public readonly int ContestU1Units = 3;"));
			Assert.That(info, Does.Contain("public readonly int ContestU2Units = 8;"));
			Assert.That(info, Does.Contain("public readonly int ContestU3Units = 24;"));
		}

		[Test]
		public void TheSixPointsAreReadThroughTheLearnedKnobSeamWithTheInfoPriorAndTheRowBounds()
		{
			var reader = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.ContestRamp.cs");
			Assert.That(reader, Does.Contain("TeamLeadRaiderKnob(\"contest.t1_ticks\", Info.ContestT1Ticks, 1425, 5700)"));
			Assert.That(reader, Does.Contain("TeamLeadRaiderKnob(\"contest.t2_ticks\", Info.ContestT2Ticks, 2250, 9000)"));
			Assert.That(reader, Does.Contain("TeamLeadRaiderKnob(\"contest.t3_ticks\", Info.ContestT3Ticks, 3375, 13500)"));
			Assert.That(reader, Does.Contain("TeamLeadRaiderKnob(\"contest.u1_units\", Info.ContestU1Units, 2, 6)"));
			Assert.That(reader, Does.Contain("TeamLeadRaiderKnob(\"contest.u2_units\", Info.ContestU2Units, 4, 16)"));
			Assert.That(reader, Does.Contain("TeamLeadRaiderKnob(\"contest.u3_units\", Info.ContestU3Units, 12, 40)"));
		}

		[Test]
		public void ThePureRampHasNoPriorConstantAndNoHardCodedReference()
		{
			var ramp = Source("mods/CA/Traits/BotModules/Squads/ContestRampCA.cs");
			Assert.That(ramp, Does.Not.Contain("Priors"), "priors are the registered ones (Info and learnables.yaml), never a production constant");
			Assert.That(ramp, Does.Not.Contain("ReferenceWaveMinUnits"), "the Hard bar is passed in by the caller");
			Assert.That(ramp, Does.Contain("int hardWaveMinUnits"));
		}

		[Test]
		public void TheSixRowsExistInTheRegistryWithTheirPriorsAndBounds()
		{
			var rows = Source("packaging/learnables.yaml");
			Assert.That(rows, Does.Contain("    contest.t1_ticks:\n        rank: 172"));
			Assert.That(rows, Does.Contain("    contest.t2_ticks:\n        rank: 173"));
			Assert.That(rows, Does.Contain("    contest.t3_ticks:\n        rank: 174"));
			Assert.That(rows, Does.Contain("    contest.u1_units:\n        rank: 175"));
			Assert.That(rows, Does.Contain("    contest.u2_units:\n        rank: 176"));
			Assert.That(rows, Does.Contain("    contest.u3_units:\n        rank: 177"));
			Assert.That(rows, Does.Contain("knob: ContestU3Units\n        bounds: min=12,max=40,safety_floor=12,unit=units\n        prior: 24"));
		}
	}
}
