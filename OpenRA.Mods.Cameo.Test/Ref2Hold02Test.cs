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
	// REF2-FIRST-HOLD-02: the pure rules. Seat 9 of the build 3 6v6 (one refinery, 7 claimable fields, bank 901, tech personality) is the first case.
	[TestFixture]
	public class Ref2Hold02Test
	{
		[Test]
		public void TheHoldIsWantedOnlyWithOneRefineryAClaimableFieldAndABankBelowThePrice()
		{
			Assert.That(Ref2Hold02.Wanted(true, 1, true, false, true, true, 901, 2000), Is.True);
			Assert.That(Ref2Hold02.Wanted(false, 1, true, false, true, true, 901, 2000), Is.False, "switch off");
			Assert.That(Ref2Hold02.Wanted(true, 0, true, false, true, true, 901, 2000), Is.False, "the opening owns the first refinery");
			Assert.That(Ref2Hold02.Wanted(true, 2, true, false, true, true, 901, 2000), Is.False, "exit: the refinery started");
			Assert.That(Ref2Hold02.Wanted(true, 1, false, false, true, true, 901, 2000), Is.False, "exit: not buildable");
			Assert.That(Ref2Hold02.Wanted(true, 1, true, true, true, true, 901, 2000), Is.False, "exit: at its max");
			Assert.That(Ref2Hold02.Wanted(true, 1, true, false, false, true, 901, 2000), Is.False, "exit: no claimable field");
			Assert.That(Ref2Hold02.Wanted(true, 1, true, false, true, false, 901, 2000), Is.False, "exit: yard lost");
			Assert.That(Ref2Hold02.Wanted(true, 1, true, false, true, true, 2000, 2000), Is.False, "exit: the bank reaches the price");
			Assert.That(Ref2Hold02.Wanted(true, 1, true, false, true, true, 0, 0), Is.False, "no price, no hold");
		}

		[Test]
		public void RefineryPowerDefenceAndTheFirstBarracksOrFactoryAreNeverHeld()
		{
			Assert.That(Ref2Hold02.Exempt(false, false, false, false), Is.False, "a radar, a helipad, a second barracks");
			Assert.That(Ref2Hold02.Exempt(true, false, false, false), Is.True);
			Assert.That(Ref2Hold02.Exempt(false, true, false, false), Is.True);
			Assert.That(Ref2Hold02.Exempt(false, false, true, false), Is.True);
			Assert.That(Ref2Hold02.Exempt(false, false, false, true), Is.True);
		}

		[Test]
		public void OnlyTheTwoUserExemptionsOfRef2FirstStand()
		{
			Assert.That(Ref2Hold02.PersonalityExempt(true, false, 0, "tech"), Is.True, "TECH may take the radar");
			Assert.That(Ref2Hold02.PersonalityExempt(true, false, 0, "Tech"), Is.True);
			Assert.That(Ref2Hold02.PersonalityExempt(false, true, 0, "tech"), Is.False, "seat 9: the helipad, a first copy of its role, is held for TECH");
			Assert.That(Ref2Hold02.PersonalityExempt(false, true, 1, "tech"), Is.False);
			Assert.That(Ref2Hold02.PersonalityExempt(false, true, 1, "rush"), Is.True, "RUSH may build a 2nd production building");
			Assert.That(Ref2Hold02.PersonalityExempt(false, true, 0, "rush"), Is.False, "a first copy of another role is not the exemption");
			Assert.That(Ref2Hold02.PersonalityExempt(true, false, 0, "rush"), Is.False, "RUSH has no radar exemption");
			Assert.That(Ref2Hold02.PersonalityExempt(true, true, 1, "expansion"), Is.False);
			Assert.That(Ref2Hold02.PersonalityExempt(true, true, 1, null), Is.False);
		}

		[Test]
		public void TheClockStartsAtTheFirstRefusalAndClearsWhenTheConditionEnds()
		{
			Assert.That(Ref2Hold02.Since(-1, true, 3480), Is.EqualTo(3480));
			Assert.That(Ref2Hold02.Since(3480, true, 4000), Is.EqualTo(3480));
			Assert.That(Ref2Hold02.Since(3480, false, 4000), Is.EqualTo(-1));
			Assert.That(Ref2Hold02.Since(-1, true, 4250), Is.EqualTo(4250), "the hold comes back when the condition is true again");
		}

		[Test]
		public void PastTheCeilingOneStartPassesAndTheClockStartsAgain()
		{
			Assert.That(Ref2Hold02.Holds(true, false, 3480, 4980, 1500), Is.True, "at the ceiling the hold still stands");
			Assert.That(Ref2Hold02.Holds(true, false, 3480, 4981, 1500), Is.False, "past it the start passes");
			Assert.That(Ref2Hold02.Holds(true, true, 3480, 3500, 1500), Is.False);
			Assert.That(Ref2Hold02.Holds(false, false, 3480, 3500, 1500), Is.False);
			Assert.That(Ref2Hold02.Holds(true, false, -1, 3500, 1500), Is.False);

			Assert.That(Ref2Hold02.AfterStart(3480, 4000, 1500), Is.EqualTo(3480), "an exempt start inside the hold does not touch the clock");
			Assert.That(Ref2Hold02.AfterStart(3480, 4981, 1500), Is.EqualTo(-1), "the one turn was used");
			Assert.That(Ref2Hold02.AfterStart(-1, 4981, 1500), Is.EqualTo(-1));
		}

		[Test]
		public void TheKnobHasItsBoundsAndTheRowItsId()
		{
			Assert.That(Ref2Hold02.CeilingKnob, Is.EqualTo("ref2.hold_max_ticks"));
			Assert.That(Ref2Hold02.CeilingPrior, Is.InRange(Ref2Hold02.CeilingMin, Ref2Hold02.CeilingMax));
			Assert.That(AblationIds.Ref2Hold02, Is.EqualTo("ref2_hold_02"));
			Assert.That(new BaseBuilderBotModuleCAInfo().Ref2Hold02, Is.False, "off in code");
		}

		const string Dir = "mods/CA/Traits/BotModules/BotModuleLogic/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheReportRepeatsTheDecisionAndChangesNothing()
		{
			// Astra 3966c727 F1: QueueBusyLogEmpty runs only while the decision log is on, so it may not start or clear the clock, compute the condition or read the knob.
			Assert.That(Source(Dir + "BaseBuilderQueueManagerCA.QueueBusy01.cs"), Does.Contain("else if (Ref2Holds(info, names.Contains, true))"));
			Assert.That(Source(Dir + "BaseBuilderQueueManagerCA.Ref2First.cs"), Does.Contain("if (observe ? Ref2Hold02Peek(info) : Ref2Hold02Holds(info))"));

			var glue = Source(Dir + "BaseBuilderQueueManagerCA.Ref2Hold02.cs");
			var at = glue.IndexOf("bool Ref2Hold02Peek(ActorInfo info)", StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThan(0));
			var peek = glue.Substring(at);
			Assert.That(peek, Does.Not.Contain("Ref2Hold02Since =").And.Not.Contain("Ref2Hold02WantedNow(").And.Not.Contain("CeilingTicks(").And.Not.Contain("Ref2Observed("));
			Assert.That(peek, Does.Contain("ref2Hold02Tick == world.WorldTick").And.Contain("baseBuilder.Ref2Hold02LastCeiling"));

			// the same pure rule answers both: held inside the ceiling, not held after it, not held without a running clock
			Assert.That(Ref2Hold02.Holds(true, false, 3480, 4980, 1500), Is.True);
			Assert.That(Ref2Hold02.Holds(true, false, 3480, 4981, 1500), Is.False);
			Assert.That(Ref2Hold02.Holds(true, false, -1, 4000, 0), Is.False);
		}
	}
}
