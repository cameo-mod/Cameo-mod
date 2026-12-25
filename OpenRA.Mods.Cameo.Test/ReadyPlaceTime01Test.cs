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

namespace OpenRA.Mods.Cameo.Test
{
	// READY-PLACE-TIME-01 (build 5 games: the 12-bot game placed 728 of 1188 buildings later than 75 ticks after ready). The margin as pure numbers, the
	// wake and the hold ends as text pins.
	[TestFixture]
	public sealed class ReadyPlaceTime01Test
	{
		const string Dir = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void LateOnTheWayMeansDecidedInTimeAndPlacedTooLate()
		{
			Assert.That(ReadyPlaceTimeCA.LateOnTheWay(100, 172, 196, 75), Is.True);
			Assert.That(ReadyPlaceTimeCA.LateOnTheWay(100, 176, 200, 75), Is.False, "the decision itself was late");
			Assert.That(ReadyPlaceTimeCA.LateOnTheWay(100, 150, 174, 75), Is.False, "in time");
			Assert.That(ReadyPlaceTimeCA.LateOnTheWay(100, -1, 200, 75), Is.False, "no order tick");
		}

		[Test]
		public void TheMarginIsTwoVisitGapsAndNeverMoreThanHalfTheLimit()
		{
			Assert.That(ReadyPlaceTimeCA.OrderMargin(75, 12), Is.EqualTo(24));
			Assert.That(ReadyPlaceTimeCA.OrderMargin(75, 1), Is.EqualTo(2));
			Assert.That(ReadyPlaceTimeCA.OrderMargin(75, 100), Is.EqualTo(37));
			Assert.That(ReadyPlaceTimeCA.OrderMargin(0, 12), Is.EqualTo(0));
		}

		[Test]
		public void TheWakePicksTheManagerAndRunsNoSecondOne()
		{
			var module = Source(Dir + "BaseBuilderBotModuleCA.cs");
			Assert.That(module, Does.Contain("currentBuilderIndex = readyWakeIndex;"));
			Assert.That(module, Does.Contain("BaseBuilderQueueEvalCA.MakeQueueSweepDue(ref builders[readyWakeIndex].WaitCooldown, world.WorldTick);"));
			var call = "builders[currentBuilderIndex].Tick(bot);";
			Assert.That(module.IndexOf(call, StringComparison.Ordinal), Is.EqualTo(module.LastIndexOf(call, StringComparison.Ordinal)));
			Assert.That(Source(Dir + "BaseBuilderBotModuleCA.ReadyPlaceTime01.cs"), Does.Not.Contain(".Tick(bot)"));
		}

		[Test]
		public void TheHoldsEndByTheOrderMargin()
		{
			Assert.That(Source(Dir + "BotModuleLogic/BaseBuilderQueueManagerCA.CrawlHold01.cs"), Does.Contain("|| baseBuilder.ReadyOrderDeadline(item));"));
			var manager = Source(Dir + "BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(manager, Does.Contain("return now - baseBuilder.CrawlReadyAt(head) + baseBuilder.ReadyOrderMargin;"));
			Assert.That(manager, Does.Contain("return now - since + baseBuilder.ReadyOrderMargin;"));
			Assert.That(AblationIds.ReadyPlaceWake01, Is.EqualTo("ready_place_wake_01"));
			Assert.That(AblationIds.ReadyPlaceDeadline01, Is.EqualTo("ready_place_deadline_01"));
		}
	}
}
