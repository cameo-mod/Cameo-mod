#region Copyright & License Information
/*
 * Copyright 2015- OpenRA.Mods.AS Developers (see AUTHORS)
 * This file is a part of a third-party plugin for OpenRA, which is
 * free software. It is made available to you under the terms of the
 * GNU General Public License as published by the Free Software
 * Foundation. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// ZERG-LEARN-01 (design 03): the plug retry backoff, cap and settle window are read from the learned knobs with the Info values
	// as priors, clamped to the safety bounds [24, 1500]. The learned read happens only when the Info switch is on and the row is
	// not ablated; otherwise, or without a learned value for a knob, the prior is used.
	[TestFixture]
	public sealed class ZergLearnBackoffTest
	{
		const string Lair = "zerg_lair";

		sealed class FakeKnobs : IBotLearnedKnobs
		{
			readonly Dictionary<string, int> values;

			public FakeKnobs(Dictionary<string, int> values) { this.values = values; }

			public bool TryResolvePermille(string knob, out int permille)
			{
				if (values.TryGetValue(knob, out permille))
					return true;

				permille = 0;
				return false;
			}
		}

		static PlugSpawnerBotModuleCAInfo ArmedInfo()
		{
			return new PlugSpawnerBotModuleCAInfo { LearnRetryBackoff = true };
		}

		[Test]
		public void TheSwitchDefaultsToOff()
		{
			Assert.That(new PlugSpawnerBotModuleCAInfo().LearnRetryBackoff, Is.False);
		}

		[Test]
		public void SwitchOffMeansNoLearnedReadEvenWithAProvider()
		{
			var provider = new FakeKnobs(new Dictionary<string, int> { [PlugSpawnerBotModuleCA.ZergLearnKnobs.Backoff] = 2000 });
			var info = new PlugSpawnerBotModuleCAInfo(); // LearnRetryBackoff = false

			Assert.That(PlugSpawnerBotModuleCA.SelectKnobs(info, ablated: false, provider), Is.Null);
		}

		[Test]
		public void AblatedRowMeansNoLearnedReadEvenWhenArmed()
		{
			var provider = new FakeKnobs(new Dictionary<string, int> { [PlugSpawnerBotModuleCA.ZergLearnKnobs.Backoff] = 2000 });

			Assert.That(PlugSpawnerBotModuleCA.SelectKnobs(ArmedInfo(), ablated: true, provider), Is.Null);
		}

		[Test]
		public void ArmedAndNotAblatedReadsTheProvider()
		{
			var provider = new FakeKnobs(new Dictionary<string, int>());

			Assert.That(PlugSpawnerBotModuleCA.SelectKnobs(ArmedInfo(), ablated: false, provider), Is.SameAs(provider));
		}

		[Test]
		public void WithoutALearnedValueTheInfoPriorsAreUsed()
		{
			var info = new PlugSpawnerBotModuleCAInfo();
			var (backoff, cap, settle) = PlugSpawnerBotModuleCA.ResolveLearnedTicks(null, info);

			Assert.That(backoff, Is.EqualTo(25));
			Assert.That(cap, Is.EqualTo(1500));
			Assert.That(settle, Is.EqualTo(24));
		}

		[Test]
		public void ALearnedPermilleScalesThePriorInsideTheSafetyBounds()
		{
			var info = new PlugSpawnerBotModuleCAInfo();
			var knobs = new FakeKnobs(new Dictionary<string, int>
			{
				[PlugSpawnerBotModuleCA.ZergLearnKnobs.Backoff] = 2000, // 25 x 2 = 50
				[PlugSpawnerBotModuleCA.ZergLearnKnobs.Cap] = 5000, // 1500 x 5 = 7500, clamped to the safety maximum
				[PlugSpawnerBotModuleCA.ZergLearnKnobs.Settle] = 0, // 24 x 0 = 0, clamped to the safety minimum
			});

			var (backoff, cap, settle) = PlugSpawnerBotModuleCA.ResolveLearnedTicks(knobs, info);
			Assert.That(backoff, Is.EqualTo(50));
			Assert.That(cap, Is.EqualTo(PlugSpawnerBotModuleCA.SafetyMaxTicks));
			Assert.That(settle, Is.EqualTo(PlugSpawnerBotModuleCA.SafetyMinTicks));
		}

		[Test]
		public void AKnobNotInTheSnapshotKeepsItsPrior()
		{
			var info = new PlugSpawnerBotModuleCAInfo();
			var knobs = new FakeKnobs(new Dictionary<string, int> { [PlugSpawnerBotModuleCA.ZergLearnKnobs.Backoff] = 1000 });

			var (backoff, cap, settle) = PlugSpawnerBotModuleCA.ResolveLearnedTicks(knobs, info);
			Assert.That(backoff, Is.EqualTo(25));
			Assert.That(cap, Is.EqualTo(1500), "a knob the snapshot does not hold uses its prior");
			Assert.That(settle, Is.EqualTo(24));
		}

		[Test]
		public void TheLearnedSettleWindowIsTheTickARefusalIsJudged()
		{
			// Settle 40 instead of the prior 24: a refusal is judged at tick 40, then the backoff (25) holds to tick 65.
			var gate = new PlugOrderGate(25, 1500, 40);
			Assert.That(gate.MayIssue(Lair, 0, pending: false), Is.True);
			gate.Issued(Lair, 0);

			Assert.That(gate.MayIssue(Lair, 39, pending: false), Is.False, "not judged inside the settle window");
			Assert.That(gate.MayIssue(Lair, 40, pending: false), Is.False, "judged refused at the learned settle tick");
			Assert.That(gate.MayIssue(Lair, 64, pending: false), Is.False);
			Assert.That(gate.MayIssue(Lair, 65, pending: false), Is.True, "backoff 25 after the refusal judged at 40");
		}

		[Test]
		public void ThePriorSettleWindowIsJudgedAtTheInfoValue()
		{
			// The settle window has no default in the gate: the caller passes the resolved value, here the Info prior.
			var settle = PlugSpawnerBotModuleCA.ResolveLearnedTicks(null, new PlugSpawnerBotModuleCAInfo()).Settle;
			var gate = new PlugOrderGate(25, 1500, settle);
			Assert.That(gate.MayIssue(Lair, 0, pending: false), Is.True);
			gate.Issued(Lair, 0);

			Assert.That(gate.MayIssue(Lair, 23, pending: false), Is.False);
			Assert.That(gate.MayIssue(Lair, 24, pending: false), Is.False, "judged at 24 (the prior)");
			Assert.That(gate.MayIssue(Lair, 48, pending: false), Is.False);
			Assert.That(gate.MayIssue(Lair, 49, pending: false), Is.True);
		}
	}
}
