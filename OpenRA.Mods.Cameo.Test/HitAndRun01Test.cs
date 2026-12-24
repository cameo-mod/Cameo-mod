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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class HitAndRun01Test
	{
		static readonly HitAndRun.Rules Policy = new(60, 40, 75, 300, 500, 40, 250, 4);
		static readonly HitAndRun.Group Party = new(1000, 100, 100, 3, false, 1, -1, false);
		static readonly HitAndRun.Reading Quiet = new(0, 0);

		[TestCase(600, 100, 0, HitAndRun.Action.Stay)]
		[TestCase(601, 100, 7500, HitAndRun.Action.Leave)]
		[TestCase(601, 100, 7600, HitAndRun.Action.Stay)]
		[TestCase(601, 200, 7600, HitAndRun.Action.Leave)]
		[TestCase(601, 0, 1, HitAndRun.Action.Stay)]
		[TestCase(601, 0, 0, HitAndRun.Action.Leave)]
		public void ClosingSpeedAndRange(int value, int speed, int gap, HitAndRun.Action answer)
		{
			var e = new[] { new HitAndRun.Enemy(value, speed, 500, gap + 500) };
			Assert.That(HitAndRun.Decide(Party, e, Quiet, Quiet, 0, 0, Policy), Is.EqualTo(answer));
		}

		[Test]
		public void OneVolleyAndNoSecondChance()
		{
			var e = new[] { new HitAndRun.Enemy(601, 100, 500, 100) };
			Assert.That(HitAndRun.Decide(Party, e, Quiet, Quiet, 30, 30, Policy), Is.EqualTo(HitAndRun.Action.FinishVolley));
			Assert.That(HitAndRun.Decide(Party with { VolleyUsed = true }, e, Quiet, Quiet, 30, 30, Policy), Is.EqualTo(HitAndRun.Action.Leave));
			Assert.That(HitAndRun.Decide(Party with { Loss = true }, e, Quiet, Quiet, 30, 30, Policy), Is.EqualTo(HitAndRun.Action.Home));
		}

		[Test]
		public void HorizonAndStrength()
		{
			var line = new[] { new HitAndRun.Enemy(400, 100, 0, 0), new HitAndRun.Enemy(300, 100, 0, 30001) };
			Assert.That(HitAndRun.Decide(Party, line, Quiet, Quiet, 1, 0, Policy), Is.EqualTo(HitAndRun.Action.Stay));
			line[1] = line[1] with { Distance = 30000 };
			Assert.That(HitAndRun.Decide(Party, line, Quiet, Quiet, 1, 0, Policy), Is.EqualTo(HitAndRun.Action.Leave));
			Assert.That(HitAndRun.Decide(Party with { Count = 2 }, line, Quiet, Quiet, 1, 1, Policy), Is.EqualTo(HitAndRun.Action.Home));
			Assert.That(HitAndRun.Decide(Party with { Waited = 500 }, line, Quiet, Quiet, 0, 0, Policy), Is.EqualTo(HitAndRun.Action.Leave));
		}

		[Test]
		public void DefaultsAllowSecondStrikeButNotAfterUnrewardedLoss()
		{
			var defenders = new[] { new HitAndRun.Enemy(601, 100, 500, 300) };
			var none = Array.Empty<HitAndRun.Enemy>();
			var stale = new HitAndRun.Reading(300, 500);
			Assert.That(HitAndRun.Decide(Party, defenders, Quiet, Quiet, 0, 0, Policy), Is.EqualTo(HitAndRun.Action.Leave));
			var waiting = Party with { Waited = Policy.Wait };
			Assert.That(HitAndRun.Decide(waiting, defenders, Quiet, stale, 0, 0, Policy), Is.EqualTo(HitAndRun.Action.Leave));
			Assert.That(HitAndRun.Decide(waiting, none, Quiet, stale, 0, 0, Policy), Is.EqualTo(HitAndRun.Action.Return));
			var again = Party with { Strikes = 2 };
			Assert.That(HitAndRun.Decide(again, none, Quiet, stale, 0, 0, Policy), Is.EqualTo(HitAndRun.Action.Stay));
			var failed = HitAndRun.FailedStrike(1100, 1000, 50, 50);
			Assert.That(HitAndRun.Decide(waiting with { Loss = failed }, none, Quiet, stale, 0, 0, Policy), Is.EqualTo(HitAndRun.Action.Home));
			Assert.That(HitAndRun.FailedStrike(1100, 1000, 50, 51), Is.False);
		}

		[TestCase(499, 0, 0, 1, HitAndRun.Action.Wait)]
		[TestCase(500, 400, 250, 1, HitAndRun.Action.Return)]
		[TestCase(500, 401, 250, 1, HitAndRun.Action.Wait)]
		[TestCase(500, 0, -1, 1, HitAndRun.Action.Return)]
		[TestCase(500, 0, 251, 1, HitAndRun.Action.Return)]
		[TestCase(500, 0, 0, 4, HitAndRun.Action.Home)]
		public void WaitAndFreshness(int waited, int value, int age, int strikes, HitAndRun.Action answer)
		{
			Assert.That(HitAndRun.Decide(Party with { Waited = waited, Strikes = strikes }, Array.Empty<HitAndRun.Enemy>(),
				Quiet, new HitAndRun.Reading(value, age), 0, 0, Policy), Is.EqualTo(answer));
		}
	}
}
