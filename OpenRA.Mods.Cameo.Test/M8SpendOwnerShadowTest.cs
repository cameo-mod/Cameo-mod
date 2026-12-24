#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class M8SpendOwnerShadowTest
	{
		static SpendLane[] Order(int e, SpendLanes remaining)
		{
			var order = new List<SpendLane>();
			while (remaining != SpendLanes.None)
			{
				var first = SpendOwnerCA.First(e, remaining);
				order.Add(first);
				remaining &= ~(SpendLanes)(1 << (int)first);
			}

			return order.ToArray();
		}

		[Test]
		public void OrderFollowsEconomicPositionAndQueueKind()
		{
			var all = SpendLanes.Buildings | SpendLanes.Units;
			foreach (var e in new[] { 0, 500 })
				Assert.That(Order(e, all), Is.EqualTo(new[] { SpendLane.Income, SpendLane.Army, SpendLane.Grow, SpendLane.Tech, SpendLane.Defence }));

			Assert.That(Order(1000, all), Is.EqualTo(new[] { SpendLane.Army, SpendLane.Grow, SpendLane.Tech, SpendLane.Defence, SpendLane.Income }));
			Assert.That(SpendOwnerCA.First(1000, SpendLanes.Buildings), Is.EqualTo(SpendLane.Grow));
			Assert.That(SpendOwnerCA.First(0, SpendLanes.Tech), Is.EqualTo(SpendLane.Tech));
		}

		[Test]
		public void ProjectsTheMeasuredRateAndAppliesStarvationPressure()
		{
			Assert.That(SpendOwnerCA.Position(500, 0, 0, 500, 4500, 1000), Is.Zero);
			Assert.That(SpendOwnerCA.Position(2500, 0, 0, 500, 4500, 1000), Is.EqualTo(500));
			Assert.That(SpendOwnerCA.Position(1500, 500, 250, 500, 4500, 1000), Is.EqualTo(1000));
			Assert.That(SpendOwnerCA.Position(4500, 0, 0, 500, 4500, 4000), Is.EqualTo(250));
		}

		[Test]
		public void ShadowWriterHasBothContractsAndNoDecisionApi()
		{
			var path = Path.Combine(AppContext.BaseDirectory, "source/mods/CA/Traits/BotModules/BotModuleLogic/SpendShadow.cs");
			var source = File.ReadAllText(path);
			Assert.That(source, Does.Contain("#if CAMEO_DEV_LOGGING").And.Contain("internal void Started("));
			foreach (var field in new[] { "spend_shadow", "spend_lane", "seat", "buyer", "buyer_instance", "origin", "issuer", "queue", "queue_actor",
				"queue_slot", "serial", "item", "cost", "lane", "e", "bank", "unpaid", "income_milli_per_tick", "owner_first", "higher_seen",
				"paid", "unpaid_ticks", "incomplete", "unknown_higher_starts", "starvation_ticks", "window" })
				Assert.That(source, Does.Contain("\"" + field + "\""));

			Assert.That(source, Does.Not.Contain("StartProduction(").And.Not.Contain("QueueOrder(").And.Not.Contain("ActorsWithTrait")
				.And.Not.Contain("SharedRandom").And.Not.Contain("public bool"));
		}

#if !CAMEO_DEV_LOGGING
		[Test]
		public void ReleaseAssemblyDoesNotContainTheShadow()
		{
			var assembly = typeof(BaseBuilderBotModuleCA).Assembly;
			Assert.That(assembly.GetType("OpenRA.Mods.CA.Traits.SpendOwnerCA"), Is.Null);
			Assert.That(assembly.GetType("OpenRA.Mods.CA.Traits.SpendShadow"), Is.Null);
			Assert.That(assembly.GetType("OpenRA.Mods.CA.Traits.ISpendShadowVoter"), Is.Null);
		}
#endif
	}
}
