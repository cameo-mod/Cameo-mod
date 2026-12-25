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
using System.Collections.Frozen;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// GENERALS-BOT-REFINERY-01: a faction without any power plant does not wait for one, and two builders of one bot order one refinery per need.
	[TestFixture]
	public sealed class GeneralsBotRefinery01Test
	{
		const string Dir = "mods/CA/Traits/BotModules/";
		static readonly FrozenSet<string> NoPlantYards = new[] { "gla_commandcenter" }.ToFrozenSet();

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static readonly Func<object, bool> Alive = _ => true;

		[Test]
		public void ANormalFactionWaitsWhileItsPlantIsOnlyUnavailable()
		{
			// Not built yet, destroyed, prerequisite missing: the rule sees zero plants and an ordinary yard, and keeps waiting.
			Assert.That(PowerPlantGateCA.Met(0, new[] { "usa_commandcenter" }, NoPlantYards), Is.False);
			Assert.That(PowerPlantGateCA.Met(1, new[] { "usa_commandcenter" }, NoPlantYards), Is.True);
		}

		[Test]
		public void ALostYardDoesNotOpenTheRule()
		{
			Assert.That(PowerPlantGateCA.Met(0, Array.Empty<string>(), NoPlantYards), Is.False);
		}

		[Test]
		public void AFactionWithoutPlantsDoesNotWait()
		{
			Assert.That(PowerPlantGateCA.Met(0, new[] { "gla_commandcenter" }, NoPlantYards), Is.True);
			Assert.That(PowerPlantGateCA.Met(0, new[] { "usa_commandcenter", "gla_commandcenter" }, NoPlantYards), Is.True);
		}

		[Test]
		public void AnEmptyListKeepsTheOldRule()
		{
			// The classic bot: the list is never filled.
			Assert.That(PowerPlantGateCA.Met(0, new[] { "gla_commandcenter" }, FrozenSet<string>.Empty), Is.False);
			Assert.That(PowerPlantGateCA.Met(2, new[] { "gla_commandcenter" }, FrozenSet<string>.Empty), Is.True);
		}

		[Test]
		public void AnOuterOrderHoldsUntilItsQueueShowsIt()
		{
			var ledger = new BuildingStartLedger();
			var order = new object();
			var queue = new object();
			ledger.Reserve(order, queue, "usa_supplycenter", 100, outer: true);
			ledger.Resolve(order, true, 100);
			Assert.That(ledger.OuterOnItsWay, Is.True);

			ledger.Begin();
			ledger.Finish(110, 60, Alive);
			Assert.That(ledger.OuterOnItsWay, Is.True, "not visible yet");

			ledger.Begin();
			ledger.Visible(queue, new object(), "usa_supplycenter");
			ledger.Finish(132, 60, Alive);
			Assert.That(ledger.OuterOnItsWay, Is.False, "the queue shows it, the ordinary count takes over");
			Assert.That(ledger.OnItsWay("usa_supplycenter"), Is.False);
		}

		[Test]
		public void ALostOuterOrderIsForgottenAfterTheGrace()
		{
			var ledger = new BuildingStartLedger();
			var order = new object();
			ledger.Reserve(order, new object(), "usa_supplycenter", 100, outer: true);
			ledger.Resolve(order, true, 100);
			ledger.Begin();
			ledger.Finish(161, 60, Alive);
			Assert.That(ledger.OuterOnItsWay, Is.False);
		}

		[Test]
		public void AnOwnOrderIsSeenByTheOtherBuilderAndHoldsNothingHere()
		{
			var ledger = new BuildingStartLedger();
			var order = new object();
			ledger.Reserve(order, new object(), "usa_supplycenter", 100);
			Assert.That(ledger.OnItsWay("usa_supplycenter"), Is.True);
			Assert.That(ledger.OnItsWay("china_supplycenter"), Is.False);
			Assert.That(ledger.OuterOnItsWay, Is.False);

			ledger.Resolve(order, false, 101);
			Assert.That(ledger.OnItsWay("usa_supplycenter"), Is.False, "a refused order is not on its way");
		}

		[Test]
		public void EveryRefineryPlaceAsksTheOneCondition()
		{
			Assert.That(Source(Dir + "BaseBuilderBotModuleCA.cs"), Does.Contain("if (!PowerPlantConditionMet())"));
			Assert.That(Source(Dir + "BotModuleLogic/BaseBuilderQueueManagerCA.cs"),
				Does.Contain("adequacy = !baseBuilder.PowerPlantConditionMet() ? RefineryAdequacy.NoPowerPlant"));
			Assert.That(Source(Dir + "BotModuleLogic/BaseBuilderQueueManagerCA.RefFirstService01.cs"),
				Does.Contain("firstServiceBudgetEnabled = !opening && baseBuilder.PowerPlantConditionMet();"));
			Assert.That(Source(Dir + "BaseBuilderBotModuleCA.PendingStarts.cs"),
				Does.Contain("if (startLedger.OuterOnItsWay && Info.RefineryTypes.Contains(info.Name))"));
		}

		[Test]
		public void OnlyTheGenericBotIsFilledFromTheTags()
		{
			var ai = Source("packaging/ai.yaml");
			Assert.That(ai, Does.Contain("\t\t\tpower: BaseBuilderBotModuleCA@generic.PowerTypes\n"));
			Assert.That(ai, Does.Contain("\t\t\tnoplantyard: BaseBuilderBotModuleCA@generic.NoPlantYardTypes\n"));
			Assert.That(ai, Does.Not.Contain("BaseBuilderBotModuleCA@classic.PowerTypes"));
			Assert.That(ai, Does.Not.Contain("BaseBuilderBotModuleCA@classic.NoPlantYardTypes"));
			Assert.That(ai, Does.Not.Contain("\t\tNoPlantYardTypes:"), "no list by hand");
		}

		[Test]
		public void ThePackBuysItsFirstSupplyBuildingAfterTheBarracks()
		{
			var pack = Source("packs/Generals/yaml/ai.yaml");
			Assert.That(pack, Does.Contain("\t\t\tusa: count usa_coldfusionreactor >= 1 & count usa_barracks >= 1\n"));
			Assert.That(pack, Does.Contain(
				"\t\t\tchina: count china_nuclearreactor+china_coldfusionreactor >= 1 & count china_barracks+china_leangbarracks >= 1\n"));
		}
	}
}
