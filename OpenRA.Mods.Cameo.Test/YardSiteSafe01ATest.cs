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
	public sealed class YardSiteSafe01ATest
	{
		[Test]
		public void ShortMoveOnlyDeploysInTheSameField()
		{
			var planned = new CPos(33, 17);
			var current = new CPos(39, 15);
			var field = new CPos(33, 11);
			Assert.That(YardSiteSafeCA.SameFieldArrival(planned, planned, field, null), Is.True);
			Assert.That(YardSiteSafeCA.SameFieldArrival(planned, current, field, new CPos(15, 36)), Is.False);
			Assert.That(YardSiteSafeCA.SameFieldArrival(planned, current, field, field), Is.True);
			Assert.That(YardSiteSafeCA.SameFieldArrival(planned, current, null, null), Is.False);
			Assert.That(YardSiteSafeCA.SameFieldArrival(planned, planned, null, null), Is.True);
		}

		[Test]
		public void ThreeArrivalFailuresParkOnlyThatFieldFor1500Ticks()
		{
			var first = default(YardArrivalFailures).Failed(10);
			Assert.That(first.Failed(259), Is.EqualTo(first));
			Assert.That(first.Blocked(259), Is.True);
			Assert.That(first.Blocked(260), Is.False);
			var rejected = first.Failed(260);
			Assert.That(rejected.Blocked(261), Is.True);
			Assert.That(default(YardArrivalFailures).Blocked(261), Is.False);
			Assert.That(rejected.Blocked(510), Is.False);
			rejected = rejected.Failed(510);
			Assert.That(rejected.Blocked(2009), Is.True);
			Assert.That(rejected.Failed(899), Is.EqualTo(rejected));
			Assert.That(rejected.Blocked(2010), Is.False);
			Assert.That(rejected.Failed(2010).Failures, Is.EqualTo(1));
		}

		[Test]
		public void FirstYardUsesTheOriginalDamageResponseAndRetreatHasAnInPlaceExit()
		{
			var path = Path.Combine(AppContext.BaseDirectory, "source/engine/McvExpansionManagerBotModule.YardSiteSafe01.cs");
			var source = File.ReadAllText(path);
			Assert.That(source, Does.Contain("constructionYards.Actors.Any(a => a.IsInWorld && !a.IsDead)")
				.And.Contain("if (safety == null)")
				.And.Contain("if (!covered && safety.TryYardRetreat")
				.And.Contain("covered ? \"not_needed\" : \"no_safe_route\"")
				.And.Contain("order.BindAfterStop = true;")
				.And.Contain("order.NextHomeCheck = now + 250;")
				.And.Contain("now - order.HomeSince < 1500")
				.And.Contain("current.Issuer == \"home_exit\""));
			Assert.That(source.IndexOf("if (!HasStandingYard())", StringComparison.Ordinal),
				Is.LessThan(source.IndexOf("now < order.NextHomeCheck", StringComparison.Ordinal)));
		}

		[Test]
		public void OwnGroundValueMustCoverTheSeenThreat()
		{
			Assert.That(YardSiteSafeCA.Covered(999, 1000), Is.False);
			Assert.That(YardSiteSafeCA.Covered(1000, 1000), Is.True);
		}

		[Test]
		public void FieldWithoutAnOrderStillReachesTheSharedHandoutPark()
		{
			var streak = (Field: -1, Count: 0);
			var park = false;
			for (var i = 0; i < 4; i++)
				(streak, park) = ExpansionPlannerBotModule.TrackMcvHandout(streak, 17, 3);

			Assert.That(park, Is.True);
		}

		[Test]
		public void ArrivalStrikeClearsTheSharedStreakAndOnlyParksItsOwnField()
		{
			var path = Path.Combine(AppContext.BaseDirectory, "source/mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.YardSiteSafe01A.cs");
			var source = File.ReadAllText(path);
			Assert.That(source, Does.Contain("fields[field] = fields.GetValueOrDefault(field).Failed(world.WorldTick);")
				.And.Contain("mcvHandout = (-1, 0);").And.Not.Contain("parkedUntil["));
		}

		[Test]
		public void HomeDeadlineSurvivesARefusedExitAndAReopenedTrip()
		{
			var path = Path.Combine(AppContext.BaseDirectory, "source/engine/McvExpansionManagerBotModule.YardSiteSafe01.cs");
			var source = File.ReadAllText(path);
			var starts = source.IndexOf("if (!yardHomeClocks.TryGetValue(mcv.ActorID, out var clock))", StringComparison.Ordinal);
			Assert.That(starts, Is.GreaterThanOrEqualTo(0));
			Assert.That(source.IndexOf("order.HomeSince = clock.Since;", starts, StringComparison.Ordinal), Is.GreaterThan(starts));
			Assert.That(source, Does.Contain("clock.Actor.IsDead || !clock.Actor.IsInWorld || clock.Actor.Owner != player")
				.And.Not.Contain("yardHomeClocks.Remove(mcv.ActorID)"));
		}
	}
}
