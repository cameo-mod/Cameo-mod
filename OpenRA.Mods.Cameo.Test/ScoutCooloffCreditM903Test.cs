#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class ScoutCooloffCreditM903Test
	{
		static List<LearnSignal> Read(ScoutCooloffCredit credit)
		{
			var rows = new List<LearnSignal>();
			credit.Collect(new LearnGameEnd(10000, 1), rows);
			return rows;
		}

		static void Follow(ScoutCooloffCredit credit, int assigned, int firstSeen)
		{
			var regions = new ScoutRegionCooloff();
			regions.Start(1, 100, 3000);
			var window = new ScoutRegionCooloff.Window(100, 3100);
			var inside = ScoutRegionCooloff.DownSignal(window, firstSeen);
			credit.Assign(1, assigned, assigned + 250, window);
			var outcome = regions.EndLook(1, assigned, firstSeen >= 0, inside ? firstSeen : -1, assigned + 250, 3000, 250, out var previous);
			credit.Finish(1, assigned, assigned + 250, previous, outcome);
			credit.Finish(1, assigned, assigned + 250, previous, outcome); // duplicate delivery is inert
		}

		[Test]
		public void ExactBoundaryAndEvidenceFloor()
		{
			var credit = new ScoutCooloffCredit();
			credit.ObserveGate(true);
			Follow(credit, 3851, -1);
			Follow(credit, 3900, 3100);
			Assert.That(Read(credit)[0].Events, Is.EqualTo((0, 0)));
			Follow(credit, 3850, -1);
			Follow(credit, 3100, -1);
			Assert.That(Read(credit)[0].Value, Is.Null);
			Follow(credit, 3900, 100);
			var rows = Read(credit);
			Assert.That(rows.Count, Is.EqualTo(1));
			Assert.That(rows[0].Knob, Is.EqualTo("scout.region_cooloff_ticks"));
			Assert.That(rows[0].Events, Is.EqualTo((2, 1)));
			Assert.That(rows[0].Value, Is.EqualTo(1.0 / 3).Within(1e-12));
			Follow(credit, 3900, 3099);
			Assert.That(Read(credit)[0].Value, Is.EqualTo(0.0));
		}

		[Test]
		public void RepeatMissRaisesTicksAndLateOrChangedWindowsCannotVote()
		{
			var c = new ScoutCooloffCredit();
			c.ObserveGate(true);
			for (var i = 0; i < 3; i++)
				Follow(c, 3100, -1);

			Assert.That(Read(c)[0].Value, Is.EqualTo(1.0));
			var prior = new ScoutRegionCooloff.Window(100, 3100);
			c.Assign(7, 3100, 3900, prior);
			c.Finish(7, 3100, 3901, prior, ScoutRegionCooloff.Signal.Down);
			c.Assign(8, 3100, 3900, prior);
			c.Finish(8, 3100, 3900, new ScoutRegionCooloff.Window(101, 3101), ScoutRegionCooloff.Signal.Down);
			c.Assign(9, 3100, 3900, prior);
			Assert.That(c.Censored, Is.EqualTo(3));
			c.ResetPending();
			Assert.That(c.Censored, Is.EqualTo(3));
			Assert.That(Read(c)[0].Events, Is.EqualTo((3, 0)));
		}

		[Test]
		public void ServiceDuringWindowLowersTicksButMissingObservationCannotVote()
		{
			var credit = new ScoutCooloffCredit();
			Assert.That(Read(credit), Is.Empty);
			credit.ObserveGate(false);
			Assert.That(Read(credit), Is.Empty);
			credit = new ScoutCooloffCredit();
			credit.ObserveGate(true);
			for (var i = 0; i < 3; i++)
				Follow(credit, 3100, 400);
			Assert.That(Read(credit)[0].Value, Is.EqualTo(-1.0));
			credit.Invalidate();
			Assert.That(Read(credit), Is.Empty);
		}
	}
}
#endif
