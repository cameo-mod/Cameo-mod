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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>TANK-SNEAK-01 TS-1 (pure rules): the package budget and demand, the launch and abort rules, the edge ring, the exposure-chosen arc and the target order.</summary>
	[TestFixture]
	public class TankSneak01Test
	{
		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void TheBudgetIsAPriorTheDemandIsTheMissingValueAndRequestedTanksCountAgainstIt()
		{
			Assert.That(TankSneak.BudgetReached(2000, 2000), Is.True);
			Assert.That(TankSneak.BudgetReached(1999, 2000), Is.False);
			Assert.That(TankSneak.BudgetReached(5000, 0), Is.False, "no prior, no package");

			Assert.That(TankSneak.Demand(0, 2000, 700, 0), Is.EqualTo(3), "ceil(2000 / 700)");
			Assert.That(TankSneak.Demand(700, 2000, 700, 0), Is.EqualTo(2));
			Assert.That(TankSneak.Demand(700, 2000, 700, 1), Is.EqualTo(1), "one already requested");
			Assert.That(TankSneak.Demand(700, 2000, 700, 5), Is.EqualTo(0), "never negative");
			Assert.That(TankSneak.Demand(2000, 2000, 700, 0), Is.EqualTo(0), "complete");
			Assert.That(TankSneak.Demand(0, 2000, 0, 0), Is.EqualTo(0), "no known price, no ask");
		}

		[Test]
		public void TheLaunchWaitsForTheFactoryPlusTheLearnedDelayAndTheAbortHasTwoCauses()
		{
			Assert.That(TankSneak.LaunchDue(100, -1, 0), Is.False, "no factory ready yet");
			Assert.That(TankSneak.LaunchDue(1499, 1000, 500), Is.False);
			Assert.That(TankSneak.LaunchDue(1500, 1000, 500), Is.True);

			Assert.That(TankSneak.AbortDue(1000, 2000, 50, 0, 150), Is.False, "exactly half left: no abort");
			Assert.That(TankSneak.AbortDue(999, 2000, 50, 0, 150), Is.True, "lost more than half");
			Assert.That(TankSneak.AbortDue(1500, 2000, 50, 2300, 150), Is.True, "a seen force above 150% of what is left");
			Assert.That(TankSneak.AbortDue(1500, 2000, 50, 2250, 150), Is.False, "a seen force at exactly 150% is tolerated");
			Assert.That(TankSneak.AbortDue(0, 0, 50, 9999, 150), Is.False, "no start value, no judgement");
			Assert.That(TankSneak.AbortDue(1500, 2000, 50, 0, 150), Is.False, "nothing seen never aborts alone");
		}

		[Test]
		public void ASlowFinalLegCanRenewTwiceAndStillArrive()
		{
			const int ArriveSquared = 4;
			Assert.That(TankSneak.DecideFinalLeg(400, ArriveSquared, false, 400, 400, 0), Is.EqualTo(TankSneak.FinalLegAction.Wait));
			Assert.That(TankSneak.DecideFinalLeg(225, ArriveSquared, true, 400, 196, 0), Is.EqualTo(TankSneak.FinalLegAction.Renew));
			Assert.That(TankSneak.DecideFinalLeg(49, ArriveSquared, true, 196, 36, 1), Is.EqualTo(TankSneak.FinalLegAction.Renew));
			Assert.That(TankSneak.DecideFinalLeg(4, ArriveSquared, true, 36, 4, 2), Is.EqualTo(TankSneak.FinalLegAction.Arrived));
		}

		[Test]
		public void TheFinalLegArrivesWhenATeammateReachesTheGoalAheadOfAStuckLeader()
		{
			const int ArriveSquared = 4;
			const long StuckLeaderDistance = 36;
			const long TeammateAtGoalDistance = 0;
			var groupDistance = Math.Min(StuckLeaderDistance, TeammateAtGoalDistance);
			Assert.That(TankSneak.DecideFinalLeg(groupDistance, ArriveSquared, true, groupDistance, groupDistance, 2),
				Is.EqualTo(TankSneak.FinalLegAction.Arrived));

			var manager = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.TankSneak.cs");
			Assert.That(manager, Does.Contain("var groupDistance = FinalGroupDistanceSquared();\n\t\t\t\tswitch (TankSneak.DecideFinalLeg(groupDistance,"));
		}

		[TestCase(100, 100, 0)]
		[TestCase(100, 121, 0)]
		[TestCase(100, 64, 2)]
		public void CirclingOrSpendingBothRenewalsReleasesTheGroup(long before, long after, int renewals)
		{
			Assert.That(TankSneak.DecideFinalLeg(144, 4, true, before, after, renewals), Is.EqualTo(TankSneak.FinalLegAction.Release));
		}

		[Test]
		public void SendingAWedgedTankBackToThePoolDoesNotCountAsAnAbortLoss()
		{
			const long LaunchValue = 2200;
			const long ReleasedValue = 1200;
			const long SurvivingValue = 1000;
			var start = TankSneak.StrengthAfterRelease(LaunchValue, ReleasedValue);
			Assert.That(start - SurvivingValue, Is.Zero);
			Assert.That(TankSneak.AbortDue(SurvivingValue, start, 50, 0, 150), Is.False);
			Assert.That(TankSneak.AbortDue(400, start, 50, 0, 150), Is.True, "a later death still counts");
		}

		[Test]
		public void TheRingRunsClockwiseAtTheInsetAndAnArcGoesBothWays()
		{
			var ring = TankSneak.Ring(0, 0, 40, 40, 4, 12);
			Assert.That(ring[0], Is.EqualTo(new TankSneak.Pt(4, 4)));
			Assert.That(ring.All(p => p.X >= 4 && p.X <= 36 && p.Y >= 4 && p.Y <= 36), Is.True, "every anchor stays on the inset rectangle");
			Assert.That(ring.All(p => p.X == 4 || p.X == 36 || p.Y == 4 || p.Y == 36), Is.True, "and on its border");
			Assert.That(ring.Distinct().Count(), Is.EqualTo(ring.Count));
			Assert.That(TankSneak.Ring(0, 0, 5, 5, 4, 12), Is.Empty, "a map too small for the inset has no ring");

			var from = TankSneak.Nearest(ring, 0, 0);
			var to = TankSneak.Nearest(ring, 40, 40);
			Assert.That(from, Is.EqualTo(0));
			var fwd = TankSneak.Arc(ring, from, to, true);
			var back = TankSneak.Arc(ring, from, to, false);
			Assert.That(fwd.First(), Is.EqualTo(ring[from]));
			Assert.That(fwd.Last(), Is.EqualTo(ring[to]));
			Assert.That(back.First(), Is.EqualTo(ring[from]));
			Assert.That(back.Last(), Is.EqualTo(ring[to]));
			Assert.That(TankSneak.Arc(ring, 99, 0, true), Is.Empty);
		}

		[Test]
		public void TheArcFollowsTheLowerSeenExposureAndTiesGoToTheShorterThenTheForwardArc()
		{
			var ring = TankSneak.Ring(0, 0, 40, 40, 4, 12);
			var from = 0;
			var to = TankSneak.Nearest(ring, 40, 40);

			// No exposure anywhere: the shorter arc wins; equal lengths take the forward one.
			var calm = TankSneak.ChooseArc(ring, from, to, _ => 0);
			var fwd = TankSneak.Arc(ring, from, to, true);
			var back = TankSneak.Arc(ring, from, to, false);
			Assert.That(calm, Is.EqualTo(fwd.Count <= back.Count ? fwd : back));

			// Exposure on the forward arc's interior pushes the route the other way, and the reverse does the opposite.
			var hotForward = fwd.Skip(1).Take(fwd.Count - 2).ToHashSet();
			Assert.That(TankSneak.ChooseArc(ring, from, to, p => hotForward.Contains(p) ? 500 : 0), Is.EqualTo(back));
			var hotBack = back.Skip(1).Take(back.Count - 2).ToHashSet();
			Assert.That(TankSneak.ChooseArc(ring, from, to, p => hotBack.Contains(p) ? 500 : 0), Is.EqualTo(fwd));

			// Negative exposure is read as 0 and the answer never depends on anything but the numbers it is given (same input, same arc).
			Assert.That(TankSneak.ChooseArc(ring, from, to, _ => -7), Is.EqualTo(calm));
			Assert.That(TankSneak.ChooseArc(ring, from, to, p => hotBack.Contains(p) ? 500 : 0), Is.EqualTo(TankSneak.ChooseArc(ring, from, to, p => hotBack.Contains(p) ? 500 : 0)));
		}

		[Test]
		public void HarvestersComeBeforeRefineriesThenTheNearestThenTheLowerId()
		{
			var s = new (uint Id, int X, int Y, bool Harvester)[]
			{
				(10, 5, 5, false),
				(11, 30, 30, true),
				(12, 28, 30, true),
				(9, 28, 30, true),
			};
			Assert.That(TankSneak.PickTarget(s, 0, 0), Is.EqualTo(3), "harvester, equally near as id 12, the lower id 9 wins");
			Assert.That(TankSneak.PickTarget(new (uint Id, int X, int Y, bool Harvester)[] { (10, 5, 5, false), (11, 2, 2, false) }, 0, 0), Is.EqualTo(1), "no harvester: the nearest refinery");
			Assert.That(TankSneak.PickTarget(new (uint Id, int X, int Y, bool Harvester)[0], 0, 0), Is.EqualTo(-1));
		}

		[Test]
		public void TheRulesFileReadsNothingFromTheWorld()
		{
			var rules = RepoFile("OpenRA.Mods.CA/Traits/BotModules/Squads/TankSneak.cs");
			Assert.That(rules, Does.Not.Contain("GetActorById"));
			Assert.That(rules, Does.Not.Contain("HomeLocation"));
			Assert.That(rules, Does.Not.Contain("World"));
			Assert.That(rules, Does.Not.Contain("QueueOrder"));
		}
	}
}
