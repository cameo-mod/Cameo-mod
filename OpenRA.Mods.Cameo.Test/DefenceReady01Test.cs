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

namespace OpenRA.Mods.Cameo.Test
{
	// DEFENCE-READY-01 slice 1 (USER D1, DEFENCE_READY_DESIGN_03 d264ff48 section 5b, Frontrunner PASS ff3b0385): the forecast hold of a READY defence runs on the
	// READY watchdog's own clock, fails open with the watchdog off, and is inert without a provider. Source pins read the copies under source/.
	[TestFixture]
	public sealed class DefenceReady01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Queue() => Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");

		static string Builder() => Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");

		[Test]
		public void TheWindowIsNeverLongerThanTheWatchdog()
		{
			Assert.That(DefenceReadyHold.Window(75, 75), Is.EqualTo(75));
			Assert.That(DefenceReadyHold.Window(500, 75), Is.EqualTo(75), "a longer configured or learned window is cut to the watchdog (USER D1)");
			Assert.That(DefenceReadyHold.Window(40, 75), Is.EqualTo(40));
			Assert.That(DefenceReadyHold.Window(-5, 75), Is.EqualTo(0));
		}

		[Test]
		public void AHoldIsWantedOnlyWhenTheRowIsOnTheProviderAsksAndTheArrivalIsInsideTheWindow()
		{
			Assert.That(DefenceReadyHold.Wanted(true, true, 60, 75, 75), Is.True);
			Assert.That(DefenceReadyHold.Wanted(false, true, 60, 75, 75), Is.False, "row off");
			Assert.That(DefenceReadyHold.Wanted(true, false, 60, 75, 75), Is.False, "provider does not ask");
			Assert.That(DefenceReadyHold.Wanted(true, true, 76, 500, 75), Is.False, "arrival after the watchdog window");
			Assert.That(DefenceReadyHold.Wanted(true, true, -1, 75, 75), Is.False, "no forecast arrival");
		}

		[Test]
		public void TheWatchdogOffMeansNoHoldAtAnyForecast()
		{
			// DESIGN_03 B2: fail open. The crawl pattern !(ReadyWatchdogOn && expired) would hold without limit here.
			for (var eta = 0; eta <= 75; eta += 15)
				Assert.That(DefenceReadyHold.Holds(true, true, eta, 75, false, 1000, 1000, 75), Is.False);
		}

		[Test]
		public void TheHoldNeverOutlivesTheWatchdogOverRandomSequences()
		{
			var rng = new Random(20261206);
			for (var run = 0; run < 500; run++)
			{
				var watchdog = rng.Next(1, 200);
				var window = rng.Next(-10, 400);
				var since = rng.Next(0, 10000);
				var held = 0;
				for (var now = since; now < since + 1000; now++)
				{
					if (!DefenceReadyHold.Holds(true, true, rng.Next(0, 300), window, true, now, since, watchdog))
						continue;

					held = now - since + 1;
				}

				Assert.That(held, Is.LessThanOrEqualTo(watchdog), $"run {run}: held {held} > watchdog {watchdog}");
			}
		}

		[Test]
		public void TheCallSiteUsesTheSharedClockAndFailsOpen()
		{
			var q = Queue();
			Assert.That(q, Does.Contain("if (supportCell == null && DefenceReadyHoldWanted(actorInfo, currentBuilding.Item)\n\t\t\t\t\t\t&& ReadyWatchdogOn && !BaseFix02CA.HoldExpired(true, world.WorldTick, world.WorldTick - ReadyHeldTicks(queue, currentBuilding.Item), baseBuilder.Info.ReadyWatchdogTicks))"),
				"the bounded support-turret pattern, ReadyHeldTicks touched only after a wanted hold");
			Assert.That(q, Does.Contain("BotQueueTransitionKind.Held, BotQueueTransitionReason.DefenceReadyHold);"));
			Assert.That(q, Does.Not.Contain("!(ReadyWatchdogOn && BaseFix02CA.HoldExpired(true, world.WorldTick, world.WorldTick - ReadyHeldTicks(queue, currentBuilding.Item), baseBuilder.Info.ReadyWatchdogTicks)))\n\t\t\t\t\t\t{\n\t\t\t\t\t\t\tEmitQueueTransition(queue, queue.Actor, currentBuilding, currentBuilding.Item, type,\n\t\t\t\t\t\t\t\tBotQueueTransitionKind.Held, BotQueueTransitionReason.DefenceReadyHold"));

			// The seen attack wins: the forecast hold sits after the support-turret hold.
			Assert.That(q.IndexOf("BotQueueTransitionReason.DefenceReadyHold", StringComparison.Ordinal),
				Is.GreaterThan(q.IndexOf("var (supportCell, supportHold) = ChooseSupportTurretCell(actorInfo, queue.Actor);", StringComparison.Ordinal)));
		}

		[Test]
		public void WithoutAProviderTheHoldIsInert()
		{
			var q = Queue();
			Assert.That(q, Does.Contain("if (defenceReadiness == null)\n\t\t\t\treturn false;"));
			Assert.That(q, Does.Contain("bool DefenceReadyHoldOn => baseBuilder.DefenceReadyHoldArmed && !ablateDefenceReady.Off(player, AblationIds.DefenceReady);"));
		}

		// The yaml arm is a separate commit (Leader arming rule: no arming merge); its pins live in DefenceReady01ArmTest.
		[Test]
		public void OffInCodeWithItsOwnRow()
		{
			Assert.That(Builder(), Does.Contain("public readonly bool DefenceReadyHold = false;"));
			Assert.That(Builder(), Does.Contain("public bool DefenceReadyHoldArmed => Info.DefenceReadyHold && switchesActive;"));
			Assert.That(AblationIds.DefenceReady, Is.EqualTo("def_ready"));
		}
	}
}
