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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using First = OpenRA.Mods.CA.Traits.HarvValueFirstFreeCA;

namespace OpenRA.Mods.Cameo.Test
{
	// HARV-VALUE-FIRST-FREE-01 (build 5 games: under the wanted harvester value, the usual blocker was no free queue). The queue choice as pure values,
	// the order and its guards as text pins.
	[TestFixture]
	public sealed class HarvValueFirstFree01Test
	{
		const string Dir = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void OnlyASerialRunningQueueWithoutAHarvesterAndWithRoomTakesIt()
		{
			Assert.That(First.Takes(true, true, false, 4, 0), Is.True);
			Assert.That(First.Takes(false, true, false, 4, 0), Is.False, "a parallel queue has no next item");
			Assert.That(First.Takes(true, false, false, 4, 0), Is.False, "a paused or empty queue would hold it");
			Assert.That(First.Takes(true, true, true, 2, 0), Is.False, "one harvester per queue, the running one counts");
			Assert.That(First.Takes(true, true, false, 1, 1), Is.False, "the queue's own limit");
			Assert.That(First.Takes(true, true, false, 1, 2), Is.True);
		}

		[Test]
		public void TheQueueThatFinishesFirstComesFirst()
		{
			Assert.That(First.Compare(10, 900, 9, "Vehicle", 20, 100, 1, "Vehicle"), Is.LessThan(0));
			Assert.That(First.Compare(10, 100, 9, "Vehicle", 10, 900, 1, "Vehicle"), Is.LessThan(0));
			Assert.That(First.Compare(10, 100, 2, "Vehicle", 10, 100, 1, "Vehicle"), Is.GreaterThan(0));
			Assert.That(First.Compare(10, 100, 1, "Ship", 10, 100, 1, "Vehicle"), Is.LessThan(0));
			Assert.That(First.Compare(10, 100, 1, "Ship", 10, 100, 1, "Ship"), Is.EqualTo(0));
		}

		[Test]
		public void TheOrderGoesBehindTheRunningItemAndCancelsNothing()
		{
			var row = Source(Dir + "UnitBuilderBotModuleCA.HarvValueFirstFree01.cs");
			Assert.That(row, Does.Contain("bot.QueueOrder(Order.StartProduction(offer.Queue.Actor, offer.Item.Name, 1, false));"));
			Assert.That(row, Does.Contain("queue.AllQueued().Any(i => types.Contains(i.Item)),"), "a harvester that is building holds the queue too");
			Assert.That(row, Does.Not.Contain("CancelProduction").And.Not.Contain("PauseProduction"));
			Assert.That(row, Does.Contain("if (!HarvValueFirstFreeOn || harvesterValue.Held)"), "no start while a harvester loss holds the rebuy");
			Assert.That(row, Does.Contain("Info.HarvValueFirstFree && harvesterByValue"), "by value only: a plain refinery stands");
			Assert.That(row, Does.Contain("!HarvesterValueDemandCA.Due(harvesterValue.Live, harvesterQueuedValue, harvesterValue.Norm) || HarvesterOverCap"));
			Assert.That(AblationIds.HarvValueFirstFree01, Is.EqualTo("harv_value_first_free_01"));
		}

		[Test]
		public void BothPathsAskOnlyWhenNoQueueIsFree()
		{
			Assert.That(Source(Dir + "UnitBuilderBotModuleCA.HarvesterTarget.cs"),
				Does.Contain("if (best == null && !early && !StartHarvFirstFree(bot))"));
			Assert.That(Source(Dir + "UnitBuilderBotModuleCA.HarvRequestEvent01.cs"),
				Does.Contain("if (!early && !StartHarvFirstFree(bot))"));
		}
	}
}
