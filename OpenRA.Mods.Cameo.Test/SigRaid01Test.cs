#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// SIG-RAID-01: the nine raid keys hand their game-end signal to the exposure record through the L1 kit. The tally takes the samples the emitter already writes as rows and asks
	/// the shared signal functions, so the in-game value equals what tools/ai/extract_raid_harv_signals.py reads from the same game's rows.
	/// </summary>
	[TestFixture]
	public sealed class SigRaid01Test
	{
		const string Bots = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void EveryRowTheEmitterWritesIsAlsoTalliedAndNothingElse()
		{
			var log = Source(Bots + "SquadManagerBotModuleCA.RaidHarvLog.cs");
			Assert.That(Regex.Matches(log, @"RaidLogEmit\(").Count, Is.EqualTo(12), "the definition and the eleven rows");
			Assert.That(Regex.Matches(log, @"RaidTally\.").Count, Is.EqualTo(11), "one note per row");
			foreach (var note in new[]
			{
				"MoveRefresh(", "WaypointLeg(", "LostReacquired(", "RadiusReacquired(", "LostExhausted(", "IncidentWindow(", "ReqMargin(", "DefenceRadius(", "RadiusExhausted(",
				"IncidentLoss(", "IncidentDecay("
			})
				Assert.That(Regex.Matches(log, @"RaidTally\." + Regex.Escape(note)).Count, Is.EqualTo(1), note);

			// the notes that read a field the emitter resets must come before the reset
			Assert.That(log.IndexOf("RaidTally.MoveRefresh(", StringComparison.Ordinal), Is.LessThan(log.IndexOf("log.LastRefreshVisible = visibleNow;", StringComparison.Ordinal)));
			var window = log.IndexOf("RaidTally.IncidentWindow(", StringComparison.Ordinal);
			Assert.That(log.IndexOf("log.FirstLossTick = -1;", window, StringComparison.Ordinal), Is.GreaterThan(window));
			Assert.That(log[..window].LastIndexOf("log.FirstLossTick = -1;", StringComparison.Ordinal), Is.LessThan(log.IndexOf("void RaidLogIncident(", StringComparison.Ordinal)));

			// made at the first sample, armed by the raid switch, handed over in the module's one collect
			Assert.That(log, Does.Contain("RaidHarvTally RaidTally => raidTally ??= new RaidHarvTally(raidLearn, () => RaidHarvOn);"));
			Assert.That(log, Does.Contain("void RaidLearnCollect(in LearnGameEnd end, ICollection<LearnSignal> into) => raidLearn.Collect(end, into);"));
			var cycling = Source(Bots + "SquadManagerBotModuleCA.Cycling.cs");
			Assert.That(Regex.Matches(cycling, @"RaidLearnCollect\(end, into\);").Count, Is.EqualTo(1));
			Assert.That(cycling.IndexOf("RaidLearnCollect(end, into);", StringComparison.Ordinal),
				Is.LessThan(cycling.IndexOf("if (IsTraitDisabled || !Info.CyclingCounter", StringComparison.Ordinal)), "before the cycling knob's early return");
		}

		[Test]
		public void TheTallyIsDevOnlyAndHoldsNoLearningArithmetic()
		{
			var tally = Source(Bots + "Squads/RaidHarvTally.cs");
			Assert.That(tally[..tally.IndexOf("using ", StringComparison.Ordinal)], Does.Contain("#if CAMEO_DEV_LOGGING"));
			Assert.That(tally.TrimEnd(), Does.EndWith("#endif"));
			foreach (var banned in new[] { "World", "Actor", "File.", "Log.Write", "GainNumerator", "StepMaxPermille", "Math.Pow", "Math.Exp", "static readonly", "static int", "static long" })
				Assert.That(tally, Does.Not.Contain(banned), banned);
		}

		static (RaidHarvTally Tally, LearnSignalSet Set) New(bool armed = true)
		{
			var set = new LearnSignalSet();
			return (new RaidHarvTally(set, () => armed), set);
		}

		static List<LearnSignal> Collect(LearnSignalSet set)
		{
			var into = new List<LearnSignal>();
			set.Collect(new LearnGameEnd(30000, 0), into);
			return into;
		}

		[Test]
		public void NineKnobsInKeyOrderAndAKeyWithoutASampleHandsOverNoEvidence()
		{
			var (_, set) = New();
			Assert.That(set.Count, Is.EqualTo(9));
			Assert.That(set.Refused, Is.Zero);
			var signals = Collect(set);
			Assert.That(signals, Has.Count.EqualTo(9));
			for (var i = 0; i < 9; i++)
			{
				Assert.That(signals[i].Knob, Is.EqualTo(RaidHarvKeys.All[i].Id));
				Assert.That(signals[i].Value, Is.Null, signals[i].Knob);
				Assert.That(signals[i].Events, Is.Null, signals[i].Knob);
			}

			Assert.That(set.RuleFaults, Is.Zero);
		}

		[Test]
		public void ASeatWithTheRaidSwitchOffHandsOverNothing()
		{
			var (tally, set) = New(armed: false);
			tally.WaypointLeg(false);
			Assert.That(Collect(set), Is.Empty);
		}

		[Test]
		public void EachKeyReadsItsCountedSamplesByTheSharedRule()
		{
			var (tally, set) = New();

			// raid.lost_recon, value 400: reacquired after 200 and 400 (median 300, target 375, error -62 each), one used-up budget (-200): (-124 - 200) / 3 = -108
			tally.LostReacquired(200, 400);
			tally.LostReacquired(400, 400);
			tally.LostExhausted(400);

			// raid.move_refresh: three eligible refreshes, two late; the hidden and the unsettled one do not count
			tally.MoveRefresh(3, true, true, 25);
			tally.MoveRefresh(4, true, true, 100);
			tally.MoveRefresh(0, true, true, 100);
			tally.MoveRefresh(9, false, true, 100);
			tally.MoveRefresh(9, true, false, 100);
			tally.MoveRefresh(9, true, true, 24);

			// raid.req_margin: one heavy loss, one light, one between; a raid that did not kill is no sample
			tally.ReqMargin(true, 700);
			tally.ReqMargin(true, 100);
			tally.ReqMargin(true, 450);
			tally.ReqMargin(false, 1000);

			// raid.recon_radius, value 8: reacquired at 8 cells (target 10, error +250), one used-up budget seen far (+200): 450 / 2 = 225; not seen far is no sample
			tally.RadiusReacquired(8, 8);
			tally.RadiusExhausted(true, 8);
			tally.RadiusExhausted(false, 8);

			tally.IncidentLoss(new RetreatOutcome(true, false));
			tally.IncidentLoss(new RetreatOutcome(false, false));

			// raid.incident_window, value 300: spans 100 and 300 (median 200, target 300): error 0, still a sample
			tally.IncidentWindow(100, 300);
			tally.IncidentWindow(300, 300);

			tally.IncidentDecay(new DecayOutcome(true, false));
			tally.IncidentDecay(new DecayOutcome(false, false));

			tally.WaypointLeg(false);
			tally.WaypointLeg(true);

			// raid.defence_radius: (200 + 200 - 200) / 3 = 66
			tally.DefenceRadius(true);
			tally.DefenceRadius(true);
			tally.DefenceRadius(false);

			var expected = new (int Error, int Up, int Down)[]
			{
				(-108, 1, 2), (-200, 1, 2), (0, 2, 1), (225, 2, 0), (-200, 0, 1), (0, 1, 1), (200, 1, 0), (-200, 1, 1), (66, 2, 1),
			};

			var signals = Collect(set);
			Assert.That(signals, Has.Count.EqualTo(9));
			for (var i = 0; i < 9; i++)
			{
				var key = RaidHarvKeys.All[i].Key;
				Assert.That(tally.Signal(key), Is.EqualTo(new RaidSignal(true, expected[i].Error)), key.ToString());
				Assert.That(signals[i].Value, Is.EqualTo(expected[i].Error / 300.0).Within(1e-12), key.ToString());
				Assert.That(signals[i].Events, Is.EqualTo((expected[i].Up, expected[i].Down)), key.ToString());
			}

			Assert.That(tally.Dropped, Is.Zero);
			Assert.That(set.RuleFaults, Is.Zero);
		}

		[Test]
		public void EveryCountedSampleIsOneEventAlsoANeutralOne()
		{
			// Workhorse review F1: a game with only neutral samples is "the value is right" evidence; its events must not be null or zero.
			var (tally, set) = New();
			tally.ReqMargin(true, 450);
			tally.MoveRefresh(2, true, true, 100);
			tally.IncidentWindow(200, 300);
			var signals = Collect(set);
			foreach (var i in new[] { (int)RaidKey.ReqMargin, (int)RaidKey.MoveRefresh, (int)RaidKey.IncidentWindow })
			{
				Assert.That(signals[i].Value, Is.EqualTo(0.0), signals[i].Knob);
				Assert.That(signals[i].Events, Is.EqualTo((1, 0)), signals[i].Knob);
			}
		}

		[Test]
		public void TheValueInForceIsTheEarliestCountedSamplesAndTheSignalStaysInsideTheClip()
		{
			var (tally, _) = New();
			tally.RadiusExhausted(false, 3);
			tally.RadiusReacquired(16, 8);
			tally.RadiusReacquired(16, 16);
			Assert.That(tally.Signal(RaidKey.ReconRadius), Is.EqualTo(RaidHarvSignals.ReconRadius(8, new[] { 16, 16 }, 0)));
			Assert.That(tally.Value(RaidKey.ReconRadius), Is.EqualTo(1.0));
		}

		[Test]
		public void TheSampleBudgetDropsAndCountsTheRest()
		{
			var (tally, _) = New();
			for (var i = 0; i < RaidHarvTally.MaxSamples + 3; i++)
				tally.WaypointLeg(false);

			Assert.That(tally.Dropped, Is.EqualTo(3));
			Assert.That(tally.Signal(RaidKey.WaypointSpacing), Is.EqualTo(new RaidSignal(true, 200)));
		}
	}
}
#endif
