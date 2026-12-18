#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	// RUSH-ESCORT-HOLD (switch row rush_escort_hold, Fable T1): the time exit is a pure helper
	// (MarchEvalCA.EscortHoldNext); these tests pin it together with the permille priors, the
	// ablation id, the learned clamps and the six ai.yaml arms.
	[TestFixture]
	public class RushEscortHold01Test
	{
		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
			"tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		[Test]
		public void NeedStartsTheTimer()
		{
			var next = MarchEvalCA.EscortHoldNext(true, -1, 100, 450);
			Assert.That(next.Since, Is.EqualTo(100));
			Assert.That(next.Holds, Is.True);
		}

		[Test]
		public void HoldsUpToAndIncludingTheLimit()
		{
			Assert.That(MarchEvalCA.EscortHoldNext(true, 100, 550, 450).Holds, Is.True);
			Assert.That(MarchEvalCA.EscortHoldNext(true, 100, 551, 450).Holds, Is.False);
		}

		[Test]
		public void ExpiredWhileStillNeededStaysExpired()
		{
			var expired = MarchEvalCA.EscortHoldNext(true, 100, 600, 450);
			Assert.That(expired.Holds, Is.False);
			Assert.That(expired.Since, Is.EqualTo(100));

			// The timer is not restarted while the need stays: no wait -> kick -> wait loop.
			var later = MarchEvalCA.EscortHoldNext(true, expired.Since, 601, 450);
			Assert.That(later.Holds, Is.False);
			Assert.That(later.Since, Is.EqualTo(100));
		}

		[Test]
		public void ClearedNeedResetsTheTimer()
		{
			var cleared = MarchEvalCA.EscortHoldNext(false, 100, 200, 450);
			Assert.That(cleared.Since, Is.EqualTo(-1));
			Assert.That(cleared.Holds, Is.False);

			var again = MarchEvalCA.EscortHoldNext(true, cleared.Since, 300, 450);
			Assert.That(again.Since, Is.EqualTo(300));
			Assert.That(again.Holds, Is.True);
		}

		[Test]
		public void PermilleDefaultsEqualTheOldAreaFactors()
		{
			const long area = 40L * 1024 * 1024;
			// leadCells 0 and bandCells 0 make the radius floor zero, so only the area factor shows.
			Assert.That(MarchEvalCA.EscortRadiusSquared(area, 0, 0, true, 2000, 3000), Is.EqualTo(2 * area));
			Assert.That(MarchEvalCA.EscortRadiusSquared(area, 0, 0, false, 2000, 3000), Is.EqualTo(3 * area));
			Assert.That(MarchEvalCA.EscortRadiusSquared(area, 0, 0, true), Is.EqualTo(2 * area));
			Assert.That(MarchEvalCA.EscortRadiusSquared(area, 0, 0, false), Is.EqualTo(3 * area));
		}

		[Test]
		public void InfoDefaultsAreOffAndInsideTheirLearnedBounds()
		{
			var info = new SquadManagerBotModuleCAInfo();
			Assert.That(info.RushEscortHold, Is.False);
			Assert.That(RefineryLearn.Resolve(null, SquadManagerBotModuleCA.RushEscortMaxHoldKnob,
				info.RushEscortHoldMaxTicks, 100, 1800), Is.EqualTo(450));
			Assert.That(RefineryLearn.Resolve(null, SquadManagerBotModuleCA.RushEscortWaitingKnob,
				info.RushEscortWaitingPermille, 1000, 6000), Is.EqualTo(2000));
			Assert.That(RefineryLearn.Resolve(null, SquadManagerBotModuleCA.RushEscortMovingKnob,
				info.RushEscortMovingPermille, 1000, 8000), Is.EqualTo(3000));
			Assert.That(RefineryLearn.Resolve(null, SquadManagerBotModuleCA.ConcaveCommitRetryKnob,
				info.ConcaveCommitRetryTicks, 20, 300), Is.EqualTo(60));
		}

		[Test]
		public void AblationIdMatchesTheSwitchRow()
		{
			Assert.That(AblationIds.RushEscortHold, Is.EqualTo("rush_escort_hold"));
		}

		[Test]
		public void AllSixGenericBlocksArmTheHold()
		{
			var count = Regex.Matches(Fixture("mcv_deploy_ai.yaml"), @"(?m)^\t\tRushEscortHold: true\b").Count;
			Assert.That(count, Is.EqualTo(6));
		}
	}
}
