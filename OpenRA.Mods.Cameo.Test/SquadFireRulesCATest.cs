using NUnit.Framework;
using OpenRA.Mods.CA.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class SquadFireRulesCATest
	{
		[Test]
		public void FirstValidContainerWinsEvenWhenTwoContainTheVictim()
		{
			var first = new string[] { "duplicate" };
			var second = new string[] { "duplicate", "other" };
			var group = SquadFireRulesCA.FirstValidOwner(new[] { first, second }, _ => true, x => System.Array.IndexOf(x, "duplicate") >= 0);
			Assert.That(group, Is.SameAs(first));
		}

		[Test]
		public void FirstOrdersAreIndependentOfHowManyWorldTicksHaveElapsed()
		{
			Assert.That(SquadFireRulesCA.CanVisitResponseUnit(firstOrder: true, idle: false), Is.True);
			Assert.That(SquadFireRulesCA.CanVisitResponseUnit(firstOrder: false, idle: false), Is.False);
			Assert.That(SquadFireRulesCA.CanVisitResponseUnit(firstOrder: false, idle: true), Is.True);
		}

		[Test]
		public void FireResponseOverridesGatherAndPoolJoinUntilExpiry()
		{
			Assert.That(SquadFireRulesCA.RankBlocks(OpenRA.Mods.CA.Traits.ArmyDuty.TeamPush, false), Is.True);
			Assert.That(SquadFireRulesCA.RankBlocks(OpenRA.Mods.CA.Traits.ArmyDuty.Idle, false), Is.True);
			Assert.That(SquadFireRulesCA.RankBlocks(OpenRA.Mods.CA.Traits.ArmyDuty.AllyDefend, false), Is.False);
			Assert.That(SquadFireRulesCA.DecisionDue(500, 500), Is.False);
			Assert.That(SquadFireRulesCA.DecisionDue(501, 500), Is.True);
		}

		[Test]
		public void HitDecisionWaitsForAtLeastOneTick()
		{
			Assert.That(SquadFireRulesCA.DecisionDue(42, 42), Is.False);
			Assert.That(SquadFireRulesCA.DecisionDue(43, 42), Is.True);
			Assert.That(SquadFireRulesCA.DecisionDue(43, -1), Is.False);
		}

		[Test]
		public void UnknownOrUnavailableThreatCannotTriggerAnAttack()
		{
			Assert.That(SquadFireRulesCA.Engage(false, true, 1000, 100, 100), Is.False);
			Assert.That(SquadFireRulesCA.Engage(true, false, 1000, 0, 100), Is.False);
			Assert.That(SquadFireRulesCA.Engage(true, true, 100, 0, 100), Is.True);
			Assert.That(SquadFireRulesCA.Engage(true, true, 200, 100, 150), Is.True);
			Assert.That(SquadFireRulesCA.Engage(true, true, 100, 200, 150), Is.False);
		}

		[Test]
		public void UnknownRetreatUsesLowestThreatThenOwnBaseDistance()
		{
			var candidates = new[]
			{
				new SquadFireRulesCA.Candidate(new CPos(1, 0), true, 5, 1, false),
				new SquadFireRulesCA.Candidate(new CPos(2, 0), true, 2, 10, false),
				new SquadFireRulesCA.Candidate(new CPos(3, 0), true, 2, 4, false),
				new SquadFireRulesCA.Candidate(new CPos(4, 0), false, 0, 0, false)
			};
			Assert.That(SquadFireRulesCA.SelectRetreat(candidates, false), Is.EqualTo(2));
		}

		[Test]
		public void VisibleSourcePrefersAnExitFromItsObservedRange()
		{
			var candidates = new[]
			{
				new SquadFireRulesCA.Candidate(new CPos(1, 0), true, 0, 1, false),
				new SquadFireRulesCA.Candidate(new CPos(2, 0), true, 4, 4, true)
			};
			Assert.That(SquadFireRulesCA.SelectRetreat(candidates, true), Is.EqualTo(1));
		}
	}
}
