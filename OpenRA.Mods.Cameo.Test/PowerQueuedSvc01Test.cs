#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;

namespace OpenRA.Mods.Cameo.Test
{
	// POWER-QUEUED-SVC-01: a queued plant adds to the projected supply only while its queue can progress (row power_queued_svc_01).
	// The rule is a pure helper; the wiring, the ablation row and the spec rows are static pins.
	[TestFixture]
	public sealed class PowerQueuedSvc01Test
	{
		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + System.AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void APlantOnAnEnabledQueueWithALiveProducerAndNoHoldCounts()
		{
			Assert.That(PowerArbiter.QueuedPlantCountsTowardProjection(true, true, false), Is.True);
		}

		[Test]
		public void ADisabledQueueDoesNotCount()
		{
			Assert.That(PowerArbiter.QueuedPlantCountsTowardProjection(false, true, false), Is.False);
		}

		[Test]
		public void AQueueWithoutALiveProducerDoesNotCount()
		{
			Assert.That(PowerArbiter.QueuedPlantCountsTowardProjection(true, false, false), Is.False);
		}

		[Test]
		public void AHeldHeadDoesNotCount()
		{
			Assert.That(PowerArbiter.QueuedPlantCountsTowardProjection(true, true, true), Is.False);
		}

		[Test]
		public void TheSwitchIsOffInCodeAndArmedInAiYaml()
		{
			Assert.That(new BaseBuilderBotModuleCAInfo().PowerQueuedService, Is.False);
			Assert.That(Regex.Matches(RepoFile("mods/cameo/ai/ai.yaml"), @"(?m)^\t\tPowerQueuedService: true$").Count, Is.EqualTo(1));
		}

		[Test]
		public void TheAblationRowIsPowerQueuedSvcAndIsInTheRegistry()
		{
			Assert.That(AblationIds.PowerQueuedSvc, Is.EqualTo("power_queued_svc_01"));
			Assert.That(AblationSpec.RegistryIds().Contains("power_queued_svc_01"), Is.True);
		}

		[Test]
		public void TheProjectionCountsAQueuedPlantOnlyThroughTheGuardedHelper()
		{
			var src = RepoFile("OpenRA.Mods.CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(src, Does.Contain("public bool PowerQueuedServiceOn => Info.PowerQueuedService && switchesActive && !ablatePowerQueuedSvc.Off(player, AblationIds.PowerQueuedSvc);"));
			Assert.That(src, Does.Contain("var queueCountsSupply = !PowerQueuedServiceOn || PowerArbiter.QueuedPlantCountsTowardProjection(queue.Enabled, queue.Actor != null && !queue.Actor.IsDead, current != null && current.Paused);"));
			Assert.That(src, Does.Contain("else if (power.Amount > 0 && queueCountsSupply)"));
		}

		[Test]
		public void TheSpecRowIsInTheIncrementCatalogue()
		{
			var inc = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(inc, Does.Contain("power_queued_svc_01: capability"));
			Assert.That(inc, Does.Contain("PowerQueuedService: true"));
		}
	}
}
