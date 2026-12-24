#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class YardSiteSafe01BTest
	{
		[TestCase(0, 0, false, false, true)]
		[TestCase(0, 2000, true, false, false)]
		[TestCase(0, 0, true, true, false)]
		[TestCase(0, 2000, true, true, true)]
		[TestCase(1000, 999, false, true, false)]
		[TestCase(1000, 1000, false, true, true)]
		[TestCase(1000, 5000, false, false, false)]
		public void ContestedNormalAndTeamSitesMustHaveAcceptedGroundCover(int seen, int own, bool enemySide, bool accepted, bool ready)
		{
			Assert.That(YardSiteSelectionCA.Ready(seen, own, enemySide, accepted), Is.EqualTo(ready));
		}

		[Test]
		public void SafeFieldRankingUsesActualRouteLengthBeforeChoosingAThreatenedField()
		{
			Assert.That(YardSiteSelectionCA.Rank(0, 38).CompareTo(YardSiteSelectionCA.Rank(0, 45)), Is.LessThan(0));
			Assert.That(YardSiteSelectionCA.Rank(0, 45).CompareTo(YardSiteSelectionCA.Rank(300, 6)), Is.LessThan(0));
		}

		[Test]
		public void WaitingClockSurvivesTwoAbortedDrivesWithoutCountingTravel()
		{
			var clock = new YardSiteSelectionCA.WaitClock(25);
			clock = clock.Order(525).Abort(1000);
			Assert.That(clock.WaitedAt(1000), Is.EqualTo(500));
			clock = clock.Order(1300).Abort(2000);
			Assert.That(clock.WaitedAt(2000), Is.EqualTo(800));
			Assert.That(clock.Expired(2699), Is.False);
			Assert.That(clock.Expired(2700), Is.True);
		}

		[Test]
		public void ThirdAbortedOrderedTripClosesFieldsEvenWhenTheStartingCellChanges()
		{
			var clock = new YardSiteSelectionCA.WaitClock(0);
			clock = clock.Order(10).Abort(500).Order(510).Abort(1000);
			Assert.That(clock.AbortedTrips, Is.EqualTo(2));
			Assert.That(clock.LocalOnly, Is.False);
			Assert.That(clock.Abort(1001).AbortedTrips, Is.EqualTo(2), "an unissued refusal is not another trip");
			clock = clock.Order(1010).Abort(1400);
			Assert.That(clock.LocalOnly, Is.True);
			Assert.That(clock.Expired(1400), Is.True);

			var path = Path.Combine(AppContext.BaseDirectory, "source/mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.YardSiteSafe01B.cs");
			var text = File.ReadAllText(path);
			Assert.That(text, Does.Contain("ResetYardProofs(search, mcv.Location, true);")
				.And.Contain("var hasField = !localOnly &&")
				.And.Contain("return BotMcvPlan.DeployHere(mcv.Location);"));
		}

		[Test]
		public void ExpiredSearchStillCyclesThroughFreshFieldAndExtensionCells()
		{
			var path = Path.Combine(AppContext.BaseDirectory, "source/mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.YardSiteSafe01B.cs");
			var text = File.ReadAllText(path);
			Assert.That(text, Does.Contain("fallback ? !search.Clock.LocalOnly || p.Candidate.Local : p.Candidate.McvField")
				.And.Contain(".OrderBy(p => p.Candidate.Local)")
				.And.Contain(".OrderBy(c => (c - field.Center).LengthSquared)")
				.And.Contain("search.FieldCursors[field.Index] = cursor;")
				.And.Contain("search.LocalCursor++;")
				.And.Contain("ProbeYardField(search, safe, mobile, zones, profile, expired)")
				.And.Contain("search.FallbackExtensionTurn = !local;")
				.And.Contain("p.Candidate.Field.Index == candidate.Field.Index")
				.And.Contain("search.Proved.Remove(proof);"));
		}

		[Test]
		public void UrgentRetreatCannotBeDeferredByTheFieldProbeBudget()
		{
			var path = Path.Combine(AppContext.BaseDirectory, "source/mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.YardSiteSafe01B.cs");
			var text = File.ReadAllText(path);
			Assert.That(text, Does.Contain("retreat ? \"mcv_yard_retreat\" : \"mcv_yard_site\"")
				.And.Contain("retreat ? null : 1, retreat ? 0 : YardRouteCells"));
		}

		[Test]
		public void WaypointsReuseTheBudgetedRouteAndRefusalsKeepTheirOriginalDeadline()
		{
			var path = Path.Combine(AppContext.BaseDirectory, "source/mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.YardSiteSafe01B.cs");
			var text = File.ReadAllText(path);
			Assert.That(text, Does.Contain("SafeRouteCA.For(player).Find")
				.And.Contain("NormalizeFrom: mcv.Location")
				.And.Contain("McvPlanVia(safe, mcv, proof.Cell, proof.Path,")
				.And.Contain("outcome == BotMcvPlanOutcome.Rejected && search.GuardUntil == 0")
				.And.Contain("search.FinalCell = null;"));
		}
	}
}
