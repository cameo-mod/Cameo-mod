#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// F7 CAPTURE-01 (FIX_PLAN_20261209B): the engineer priority pass tries every candidate (row eng_prio_all_candidates, off in code, armed in
	// the genericbot EngineerBotModule block), and the capture decisions are logged. World-free: registry, yaml arming and source pins.
	[TestFixture]
	public sealed class EngCapture03Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void PriorityAllCandidatesRowIsRegisteredAndOffInCode()
		{
			Assert.That(AblationSpec.RegistryIds(), Does.Contain(AblationIds.EngPriorityAllCandidates));
			Assert.That(new EngineerBotModuleInfo().PriorityPassAllCandidates, Is.False, "off in code");
		}

		[Test]
		public void PriorityAllCandidatesIsArmedOnlyInTheGenericEngineerBlock()
		{
			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(yaml, "PriorityPassAllCandidates: true").Count, Is.EqualTo(1),
				"one armed row");
			var engineer = yaml.IndexOf("\n\tEngineerBotModule:", StringComparison.Ordinal);
			Assert.That(engineer, Is.GreaterThanOrEqualTo(0), "EngineerBotModule block not found in ai.yaml");
			Assert.That(yaml.IndexOf("PriorityPassAllCandidates: true", StringComparison.Ordinal), Is.GreaterThan(engineer),
				"the armed row sits inside the EngineerBotModule block");
		}

		[Test]
		public void PriorityPassWiresTheAllCandidatesRowAndTheCaptureRows()
		{
			var engineer = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");
			StringAssert.Contains("var attempts = PriorityAllOn ? 0 : Math.Min(capturers.Count, ordered.Count);", engineer,
				"the old attempt cap is skipped when the row is on");
			StringAssert.Contains("next = PriorityAllCandidates(bot, leases, capturers, ordered, next);", engineer);
			StringAssert.Contains("bool PriorityAllOn => Info.PriorityPassAllCandidates && !ablatePriorityAll.Off(player, AblationIds.EngPriorityAllCandidates);", engineer);
			StringAssert.Contains("decisionHub = world.WorldActor.TraitOrDefault<CameoLogHub>();", engineer);
			StringAssert.Contains("RecordCapture(world.WorldTick, \"random\", sent ? \"assigned\" : \"refused\"", engineer);
		}
	}
}
