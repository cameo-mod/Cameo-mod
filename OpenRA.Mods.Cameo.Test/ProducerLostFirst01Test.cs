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
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class ProducerLostFirst01Test
	{
		static readonly RichBankCA.Producer[] Candidates =
		[
			new("barracks", new[] { "Infantry" }),
			new("warfactory", new[] { "Vehicle" }),
			new("airfield", new[] { "Aircraft" }),
		];

		static RichBankCA.ProducerHistory G5BeforeLosses()
		{
			var history = new RichBankCA.ProducerHistory();
			history.NoteStanding("Infantry");
			history.NoteStanding("Vehicle");
			history.NoteRates([new("Infantry", true, 600), new("Vehicle", true, 1100)]);
			return history;
		}

		[Test]
		public void At8111OneBarracksStillStands()
		{
			var history = G5BeforeLosses();
			history.BeginStanding();
			history.NoteStanding("Infantry");
			history.NoteStanding("Vehicle");
			Assert.That(history.HasLoss, Is.False);
			Assert.That(history.Wants(Candidates, new HashSet<string>()), Is.Null);
		}

		[Test]
		public void At9368LastBarracksLostWhileVehicleProductionStands()
		{
			var history = G5BeforeLosses();
			history.BeginStanding();
			history.NoteStanding("Vehicle");
			Assert.That(history.Wants(Candidates, new HashSet<string>()), Is.EqualTo(new[] { "barracks" }));
			Assert.That(history.Wants(Candidates, new HashSet<string> { "Infantry" }), Is.Null, "a queued variant supplies the same production type");
		}

		[Test]
		public void At9705NeitherQueueExistsAndPreviouslyBusyTypesKeepTheirSpendingOrder()
		{
			var history = G5BeforeLosses();
			history.BeginStanding();
			history.NoteRates(Array.Empty<RichBankCA.Queue>());
			Assert.That(history.Wants(Candidates, new HashSet<string>()), Is.EqualTo(new[] { "warfactory", "barracks" }));
			Assert.That(history.Wants(Candidates, new HashSet<string> { "Vehicle" }), Is.EqualTo(new[] { "barracks" }));
			Assert.That(history.Wants(new[] { Candidates[2] }, new HashSet<string>()), Is.Null, "an unopened type is never a replacement");
		}

		[Test]
		public void LostProducerBypassesBothDiscretionaryHoldsButProtectsTheFirstTwoRefineries()
		{
			Assert.That(RichBankCA.HasFirstTwoRefineries(0), Is.False);
			Assert.That(RichBankCA.HasFirstTwoRefineries(1), Is.False);
			Assert.That(RichBankCA.HasFirstTwoRefineries(2), Is.True);

			var path = Path.Combine(AppContext.BaseDirectory, "source/mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs");
			Assert.That(File.ReadAllText(path), Does.Contain("if (feasible && !LostProducerOffer(s, c) && RefFirstServiceBlocks")
				.And.Contain("!LostProducerOffer(s, c) || !RichBankCA.HasFirstTwoRefineries")
				.And.Contain("c.Name == admitted && keepRefineryHold && RefineryBeforeTechBlocks"));
		}

		[Test]
		public void NoStandingYardClosesRecoveryAndEveryLostNameReachesRichBank()
		{
			var directory = Path.Combine(AppContext.BaseDirectory, "source/mods/CA/Traits/BotModules/BotModuleLogic");
			var replacement = File.ReadAllText(Path.Combine(directory, "BaseBuilderQueueManagerCA.ProducerLostFirst01.cs"));
			Assert.That(replacement.Replace("\r\n", "\n"), Does.Contain("!ConstructionYardBuildings.Actors.Any(a => a.IsInWorld && !a.IsDead && a.Owner == player))\n\t\t\t\treturn null;"));

			var richBank = File.ReadAllText(Path.Combine(directory, "BaseBuilderQueueManagerCA.RichBank01.cs"));
			Assert.That(richBank, Does.Contain("richBankWants = richBankWants == null ? s.LostProducers")
				.And.Contain(": s.LostProducers.Concat(richBankWants).Distinct(StringComparer.Ordinal).ToArray();")
				.And.Contain("s.RichProducers = richBankWants;"));
		}

		[TestCase(false, false, 850, 1, true)]
		[TestCase(false, false, 849, 1, false)]
		[TestCase(false, false, 900, 2, false)]
		[TestCase(true, false, 0, 1, false)]
		[TestCase(false, true, 1000, 1, false)]
		public void EarlyRefundRequiresAnUnprotectedUniqueHeadWithAtMostFifteenPercentPaid(
			bool ready, bool protectedItem, int remaining, int names, bool allowed)
		{
			Assert.That(RichBankCA.MayPreempt(ready, protectedItem, 1000, remaining, names), Is.EqualTo(allowed));
		}
	}
}
