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
	// not ablated; otherwise, or without a learned value for a knob, the prior is used. The switch and ablation gating live in the
	// module's Created (short-circuit) and are covered by the static review, not by these pure seams.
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

		[Test]
		public void TheSwitchDefaultsToOff()
		{
			Assert.That(new PlugSpawnerBotModuleCAInfo().LearnRetryBackoff, Is.False);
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

		[Test]
		public void ReTimingKeepsTheOutstandingOrderAndAppliesTheNewSettle()
		{
			// Issued at 0 under settle 24. Re-timed to settle 40 while outstanding: the order is not reset, and the
			// refusal is judged at the new settle tick (40), not at the old one (24).
			var gate = new PlugOrderGate(25, 1500, 24);
			Assert.That(gate.MayIssue(Lair, 0, pending: false), Is.True);
			gate.Issued(Lair, 0);

			gate.SetTimings(25, 1500, 40);
			Assert.That(gate.MayIssue(Lair, 24, pending: false), Is.False, "the old settle no longer judges it");
			Assert.That(gate.MayIssue(Lair, 39, pending: false), Is.False);
			Assert.That(gate.MayIssue(Lair, 40, pending: false), Is.False, "judged refused at the new settle tick");
			Assert.That(gate.MayIssue(Lair, 64, pending: false), Is.False);
			Assert.That(gate.MayIssue(Lair, 65, pending: false), Is.True);
		}

		[Test]
		public void ReTimingAppliesTheSafetyGuards()
		{
			// Zero timings are clamped like the constructor: backoff 1, cap 1, settle 1.
			var gate = new PlugOrderGate(25, 1500, 24);
			gate.SetTimings(0, 0, 0);

			Assert.That(gate.MayIssue(Lair, 0, pending: false), Is.True);
			gate.Issued(Lair, 0);
			Assert.That(gate.MayIssue(Lair, 1, pending: false), Is.False, "judged refused after one tick");
			Assert.That(gate.MayIssue(Lair, 2, pending: false), Is.True, "backoff clamped to one tick");
		}
	}
}
