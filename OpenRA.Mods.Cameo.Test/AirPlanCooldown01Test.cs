#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class AirPlanCooldown01Test
	{
		static readonly AirPlanFailures.Key Route = new(1372, 924, 1368);
		static readonly AirPlanFailures.Geometry Facts = new(new CPos(3, 5), new CPos(35, 18), 1, 2);

		[Test]
		public void OnlyAssignmentStoresAnActualAirAttempt()
		{
			var root = Path.Combine(TestContext.CurrentContext.TestDirectory, "source");
			var code = File.ReadAllText(Path.Combine(root, "mods/Fransbot/Traits/FransTransportCommanderBotModule.cs"));
			Assert.That(code, Does.Contain("mission.IsRunMission && IsAirTransport(transport)"));
			Assert.That(code, Does.Contain("if (failures != null && mission.RunMissionId != null && airTested)"));
			Assert.That(code, Does.Contain("failures.Record(key, facts, world.WorldTick, Info.TransportPlanFailureRetryCooldown, success)"));
			var yaml = File.ReadAllText(Path.Combine(root, "packaging/ai.yaml")).Replace("\r", "");
			Assert.That(yaml.Split("AirPlanCooldown@").Length, Is.EqualTo(2));
			Assert.That(yaml, Does.Contain("AirPlanCooldown@generic:\n\t\tRequiresCondition: genericbot\n\t\tRememberFailures: true"));
		}

		[Test]
		public void FirstAttemptAndOtherActorsAreNeverSuppressed()
		{
			var memo = new AirPlanFailures();
			Assert.That(new AirPlanCooldownInfo().RememberFailures, Is.False);
			Assert.That(memo.Holds(Route, Facts, 16920, 2), Is.False);
			memo.Record(Route, Facts, 16920, 1500, false);
			Assert.That(memo.Holds(Route with { Target = 925 }, Facts, 17296, 2), Is.False);
			Assert.That(memo.Holds(Route with { Passenger = 1373 }, Facts, 17296, 2), Is.False);
			Assert.That(memo.Holds(Route with { Craft = 1369 }, Facts, 17296, 2), Is.False);
			foreach (var tick in new[] { 17296, 17672, 18048, 18419 })
				Assert.That(memo.Holds(Route, Facts, tick, 2), Is.True);
			Assert.That(memo.Holds(Route, Facts, 18420, 2), Is.False);
			Assert.That(memo.Holds(Route, Facts, 18424, 2), Is.False);
		}

		[Test]
		public void GeometryRevisionsAndSuccessReopenWithoutRenewingOldProofs()
		{
			var memo = new AirPlanFailures();
			memo.Record(Route, Facts, 11, 1500, false);
			Assert.That(memo.Holds(Route, Facts with { Pickup = new CPos(5, 5) }, 12, 2), Is.True);
			Assert.That(memo.Holds(Route, Facts with { Pickup = new CPos(6, 5) }, 12, 2), Is.False);
			Assert.That(memo.Holds(Route, Facts with { Drop = new CPos(35, 21) }, 12, 2), Is.False);
			Assert.That(memo.Holds(Route, Facts with { Terrain = 2 }, 12, 2), Is.False);
			var changed = Facts with { Risk = 3 };
			Assert.That(memo.Holds(Route, changed, 12, 2), Is.False);
			memo.Record(Route, changed, 100, 1500, false);
			memo.Record(Route with { Craft = 99 }, Facts, 1511, 1500, false);
			Assert.That(memo.Holds(Route, changed, 1511, 2), Is.True);
			memo.Record(Route, changed, 1512, 1500, true);
			Assert.That(memo.Holds(Route, changed, 1513, 2), Is.False);
			memo.Record(Route, Facts, 1514, 0, false);
			Assert.That(memo.Holds(Route, Facts, 1514, 2), Is.False);
			memo.Clear();
			Assert.That(memo.Holds(Route with { Craft = 99 }, Facts, 1515, 2), Is.False);
		}
	}
}
