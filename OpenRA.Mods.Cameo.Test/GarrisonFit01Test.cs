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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// GARRISON-FIT-01: the garrison fill takes the nearest walker that fits the capacity left, instead of stopping at the nearest walker when that one does not fit.
	/// The switch is off in code and armed later by the Orchestrator; the ablation row is gc_garrison_fit. Static pins only: the fill runs inside the bot tick.
	/// </summary>
	[TestFixture]
	public sealed class GarrisonFit01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheSwitchIsOffInCode()
		{
			Assert.That(new GarrisonContestBotModuleInfo().GarrisonFitNearest, Is.False);
		}

		[Test]
		public void TheAblationRowIsGcGarrisonFitAndIsInTheRegistry()
		{
			Assert.That(AblationIds.GarrisonFit, Is.EqualTo("gc_garrison_fit"));
			Assert.That(AblationSpec.RegistryIds().Contains("gc_garrison_fit"), Is.True);
		}

		[Test]
		public void TheFillIsGatedByTheSwitchAndTheRowAndKeepsTheOldPath()
		{
			var src = Source("mods/Cameo/Traits/BotModules/GarrisonContestBotModule.cs");
			Assert.That(src, Does.Contain("AblationLatch ablateGarrisonFit;"));
			Assert.That(src, Does.Contain("Info.GarrisonFitNearest && !ablateGarrisonFit.Off(player, AblationIds.GarrisonFit)"));
			// Sorted once per garrison: distance, then the ActorID tiebreak.
			Assert.That(src, Does.Contain("var byDistance = fitNearest"));
			Assert.That(src, Does.Contain(".ThenBy(p => p.ActorID)"));
			// The nearest walker that fits is taken; a walker that does not fit is skipped, and no fit at all ends the fill.
			Assert.That(src, Does.Contain("if (Fits(weight, candidateWeight))"));
			Assert.That(src, Does.Contain("if (pick == null)"));
			Assert.That(src, Does.Contain("byDistance.Remove(pick);"));
			// The old path is still there for the switch-off and ablated cases.
			Assert.That(src, Does.Contain("if (!Fits(weight, w))"));
		}

		[Test]
		public void TheSwitchRowIsInTheGarrisonContestBlockAndStaysOff()
		{
			var yaml = Source("packaging/ai.yaml").Split('\n');
			var start = Array.FindIndex(yaml, l => l == "\tGarrisonContestBotModule:");
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "the GarrisonContestBotModule block");
			var end = Array.FindIndex(yaml, start + 1, l => !l.StartsWith("\t\t") && l.Length > 0 && !l.StartsWith("\t#"));
			var block = yaml.Skip(start).Take(end - start).ToArray();
			Assert.That(block, Does.Contain("\t\tGarrisonFitNearest: false"));
		}
	}
}
