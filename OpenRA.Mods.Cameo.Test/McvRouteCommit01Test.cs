// MCV-ROUTE-COMMIT-01 (row mcv_route_commit_01): the idle clock of an MCV hand-out starts at the manager's order. Pure tests and source pins.
using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using DeployBreaker = OpenRA.Mods.Cameo.Traits.BotModules.ExpansionPlannerBotModule.McvDeployFailure;
using RouteCommit = OpenRA.Mods.Cameo.Traits.BotModules.ExpansionPlannerBotModule.McvRouteCommit;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class McvRouteCommit01Test
	{
		const string Planner = "mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// Game 3dc39282, MCV 1145: abort and probe at 13,730, the manager's order at 13,774, the guard pass at 13,782.
		[Test]
		public void TheGameShape()
		{
			Assert.That(DeployBreaker.IsFailure(13730, 13782, true, true), Is.True, "before: 52 ticks after the ask = idle_past_grace, although the order is 8 ticks old");
			Assert.That(RouteCommit.IsFailure(13730, 13760, true, true, false, 20), Is.False, "asked, not ordered: the MCV is stopping");
			Assert.That(RouteCommit.IsFailure(13774, 13782, true, true, true, 20), Is.False, "ordered 8 ticks ago: inside the order latency");
			Assert.That(RouteCommit.IsFailure(13774, 13834, true, true, true, 20), Is.True, "still idle at the next guard pass: a real failure");
		}

		[Test]
		public void OnlyTheFirstOrderForTheSameSiteStartsTheClock()
		{
			var site = new CPos(67, 59);
			Assert.That(RouteCommit.StartsClock(false, BotMcvPlanOutcome.Ordered, site, site), Is.True);
			Assert.That(RouteCommit.StartsClock(true, BotMcvPlanOutcome.Ordered, site, site), Is.False, "the manager's 20-tick re-issue never restarts it");
			Assert.That(RouteCommit.StartsClock(false, BotMcvPlanOutcome.Ordered, new CPos(60, 60), site), Is.False, "an order for another cell is not this hand-out");
			Assert.That(RouteCommit.StartsClock(false, BotMcvPlanOutcome.Ordered, null, site), Is.False);
			Assert.That(RouteCommit.StartsClock(false, BotMcvPlanOutcome.Rejected, site, site), Is.False);
			Assert.That(RouteCommit.StartsClock(false, BotMcvPlanOutcome.Abandoned, site, site), Is.False);
		}

		[Test]
		public void AHandoutThatIsNeverOrderedStillFails()
		{
			var bound = DeployBreaker.DeployGraceTicks + RouteCommit.UnorderedScans * 20;
			Assert.That(bound, Is.EqualTo(90));
			Assert.That(RouteCommit.IsFailure(1000, 1000 + bound - 1, true, true, false, 20), Is.False);
			Assert.That(RouteCommit.IsFailure(1000, 1000 + bound, true, true, false, 20), Is.True, "no wait without an end");
			Assert.That(RouteCommit.IsFailure(1000, 1030, true, true, false, 0), Is.True, "no manager found: the old grace");
			Assert.That(RouteCommit.IsFailure(1000, 5000, false, true, false, 20), Is.False, "a moving MCV never fails");
			Assert.That(RouteCommit.IsFailure(1000, 5000, true, false, true, 20), Is.False, "a dead MCV never fails");
		}

		[Test]
		public void TheWiring()
		{
			var planner = Source(Planner + ".cs");
			Assert.That(planner, Does.Contain("public readonly bool McvRouteCommit = false;"), "code default off");

			var part = Source(Planner + ".McvRouteCommit01.cs");
			Assert.That(part, Does.Contain("bool McvRouteCommitOn => Info.McvRouteCommit && McvSingleIssuerArmed && !ablateMcvRouteCommit.Off(player, AblationIds.McvRouteCommit01);"));
			Assert.That(part, Does.Contain("if (!McvRouteCommitOn)\n\t\t\t\treturn McvDeployFailure.IsFailure(pending.IssueTick, now, mcv.IsIdle, alive);"), "row off = the old test");
			foreach (var banned in new[] { "QueueOrder", "FindPath", "PathMightExist", "parkedUntil" })
				Assert.That(part, Does.Not.Contain(banned), banned);

			Assert.That(Source(Planner + ".McvSafe.cs"), Does.Contain("|| !McvHandoutFailed(pending, mcv, now))"));
			Assert.That(Source(Planner + ".McvIssuer.cs"), Does.Contain("McvRouteCommitReceipt(id, plan, outcome);"));
			Assert.That(AblationIds.McvRouteCommit01, Is.EqualTo("mcv_route_commit_01"));

			var ai = Source("packaging/ai.yaml");
			Assert.That(ai.Split("\n\t\tMcvRouteCommit: true\n").Length - 1, Is.EqualTo(1), "armed once, in the genericbot planner block");
			Assert.That(ai.IndexOf("\n\t\tMcvRouteCommit: true\n", StringComparison.Ordinal), Is.GreaterThan(ai.IndexOf("\n\t\tMcvDeployFailPark: true\n", StringComparison.Ordinal)));
		}
	}
}
