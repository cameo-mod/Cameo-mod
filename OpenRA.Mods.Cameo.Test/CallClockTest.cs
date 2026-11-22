#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>RR_TICK_CENSUS_01 hit #3: the saturation-latch probe counts elapsed world ticks (pure rule + source pins).</summary>
	[TestFixture]
	public sealed class CallClockTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Manager = "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs";

		[Test]
		public void FirstCallAndEveryTickCallsReturnOne()
		{
			var clock = new CallClock();
			Assert.That(clock.Elapsed(500), Is.EqualTo(1), "first call");
			for (var t = 501; t < 520; t++)
				Assert.That(clock.Elapsed(t), Is.EqualTo(1), "N = 1: one tick between calls");
		}

		[Test]
		public void AGatedModuleSeesTheVisitGap()
		{
			var clock = new CallClock();
			clock.Elapsed(0);
			Assert.That(clock.Elapsed(8), Is.EqualTo(8));
			Assert.That(clock.Elapsed(16), Is.EqualTo(8));
			Assert.That(clock.Elapsed(16), Is.EqualTo(1), "a repeated tick never returns 0 or less");
		}

		[TestCase(1)]
		[TestCase(2)]
		[TestCase(3)]
		[TestCase(1500)]
		public void ProbeWithElapsedOneMatchesTheOldPerCallDecrement(int delay)
		{
			var oldTimer = delay;
			var newTimer = delay;
			for (var call = 0; call < delay * 3 + 5; call++)
			{
				// old model, verbatim
				bool oldDue;
				if (--oldTimer > 0)
					oldDue = false;
				else
				{
					oldTimer = delay;
					oldDue = true;
				}

				Assert.That(BaseBuilderQueueEvalCA.LatchProbeDue(ref newTimer, delay, 1), Is.EqualTo(oldDue), $"call {call}");
				Assert.That(newTimer, Is.EqualTo(oldTimer), $"call {call}");
			}
		}

		[Test]
		public void AGatedProbeFiresAfterTheNominalWorldTicksNotNTimesLater()
		{
			// N = 8, delay 1500: due at the first visit at or after 1500 world ticks (tick 1504), not at 12000.
			const int delay = 1500;
			var timer = delay;
			var clock = new CallClock();
			clock.Elapsed(0);
			var firedAt = -1;
			for (var now = 8; now <= 13000 && firedAt < 0; now += 8)
				if (BaseBuilderQueueEvalCA.LatchProbeDue(ref timer, delay, clock.Elapsed(now)))
					firedAt = now;

			Assert.That(firedAt, Is.EqualTo(1504));
			Assert.That(timer, Is.EqualTo(delay), "re-armed to a full delay");
		}

		[Test]
		public void TheProbeReceivesTheElapsedTicksAndTheClockRunsFirstInTick()
		{
			var text = Source(Manager);
			Assert.That(text, Does.Contain("BaseBuilderQueueEvalCA.LatchProbeDue(ref failRetryTicks, baseBuilder.Info.StructureProductionResumeDelay, ProbeElapsed)"));
			Assert.That(text, Does.Contain("int ProbeElapsed => ablateProbeInterval.Off(player, AblationIds.RrProbeInterval) ? 1 : tickElapsed;"));
			var tick = text.IndexOf("public void Tick(IBot bot)", StringComparison.Ordinal);
			Assert.That(tick, Is.GreaterThan(0));
			var body = text.Substring(tick, 200).Replace("\t", "").Replace("\n", " ");
			Assert.That(body, Does.Contain("{ tickElapsed = tickClock.Elapsed(world.WorldTick);"), "the clock is read before any early return");
			Assert.That(AblationIds.RrProbeInterval, Is.EqualTo("rr_probe_interval"));
		}

		[Test]
		public void TheNewBaseCheckSubtractsTheElapsedTicksAndOnlyOneDecrementRemains()
		{
			var text = Source(Manager);
			Assert.That(text, Does.Contain("(checkForBasesTicks -= BasesElapsed) <= 0"));
			Assert.That(text, Does.Contain("int BasesElapsed => ablateBasesInterval.Off(player, AblationIds.RrBasesInterval) ? 1 : tickElapsed;"));
			Assert.That(text, Does.Not.Contain("--checkForBasesTicks"), "no per-call decrement remains");
			Assert.That(AblationIds.RrBasesInterval, Is.EqualTo("rr_bases_interval"));
		}

		[TestCase(1500)]
		[TestCase(3)]
		public void TheBasesCountdownAtElapsedOneMatchesTheOldPreDecrement(int delay)
		{
			var oldTicks = delay;
			var newTicks = delay;
			for (var call = 0; call < delay * 2 + 3; call++)
			{
				var oldDue = --oldTicks <= 0;
				var newDue = (newTicks -= 1) <= 0;
				Assert.That(newDue, Is.EqualTo(oldDue));
				if (oldDue)
					oldTicks = newTicks = delay;
			}
		}

		[Test]
		public void ResetForgetsThePreviousCallSoADisabledSpellIsNotCounted()
		{
			var clock = new CallClock();
			clock.Elapsed(100);
			clock.Reset();
			Assert.That(clock.Elapsed(5000), Is.EqualTo(1));
			Assert.That(clock.Elapsed(5008), Is.EqualTo(8));
		}

		[Test]
		public void TheAttackForceDelaySubtractsTheElapsedTicksAndTheClockRunsFirstAndResetsOnEnable()
		{
			var text = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.cs");
			Assert.That(text, Does.Contain("(minAttackForceDelayTicks -= AttackDelayElapsed) <= 0"));
			Assert.That(text, Does.Contain("int AttackDelayElapsed => ablateAttackDelay.Off(Player, AblationIds.RrAttackDelay) ? 1 : assignRolesElapsed;"));
			Assert.That(text, Does.Not.Contain("--minAttackForceDelayTicks"));
			var method = text.IndexOf("void AssignRolesToIdleUnits(IBot bot)", StringComparison.Ordinal);
			Assert.That(method, Is.GreaterThan(0));
			Assert.That(text.Substring(method, 160).Replace("\t", "").Replace("\n", " "), Does.Contain("{ assignRolesElapsed = assignRolesClock.Elapsed(World.WorldTick);"));
			Assert.That(text, Does.Contain("assignRolesClock.Reset();"));
			Assert.That(AblationIds.RrAttackDelay, Is.EqualTo("rr_attack_delay"));
		}
	}
}
