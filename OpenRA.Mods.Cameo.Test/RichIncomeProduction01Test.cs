#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// RICH-INCOME-01: the rich-bank production row also opens when income plus bank is above what the unit queues can spend. The numbers are log rows of the packaged
	/// games of 2026-12-23 (3v4: 87845984, 3v3: b0c14915): income, bank and capacity in credits per 750 ticks.
	/// </summary>
	[TestFixture]
	public class RichIncomeProduction01Test
	{
		const string Logic = "OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/";
		static readonly EconStateCA.Policy P = new(750, 250, 1500, 250, 250, 300, 900, 4500, 1250, 1000, 1000, 0);

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		static EconStateCA.Reading Read(long income, long bank, long capacity, bool busy = true) => new(true, 0, income, busy, 750, income + bank, capacity);

		static bool BankShort(long bank, long capacity) => ProdCapCA.Short(true, bank, 0, 2, 0, capacity, 1000);

		[TestCase(6142, 1804, 2250, 4271)] // 3v4, seat 6: the slot went to the communications center
		[TestCase(9866, 772, 8459, 8663)] // 3v4, seat 6: the slot went to the Temple of Nod
		[TestCase(6246, 533, 2249, 7000)] // 3v3, seat 5: the slot went to the service depot
		public void TheIncomeOpensTheRowWhereTheBankStaysShut(long income, long bank, long capacity, int tick)
		{
			var incomeShort = EconStateCA.HeadroomOpens(P, Read(income, bank, capacity), tick);
			Assert.That(BankShort(bank, capacity), Is.False, "the bank test of build 5");
			Assert.That(incomeShort, Is.True);
			Assert.That(RichBankCA.Open(BankShort(bank, capacity) || incomeShort, false, true, 0), Is.True);
			Assert.That(RichBankCA.Open(incomeShort, false, true, 1), Is.False, "one production building at a time");
			Assert.That(RichBankCA.Open(incomeShort, false, false, 0), Is.False, "growth stays the economy state's word");
		}

		[Test]
		public void ABotWhoseQueuesSpendTheIncomeIsNotRich()
		{
			Assert.That(EconStateCA.HeadroomOpens(P, Read(5575, 112, 6655), 8552), Is.False, "3v4, seat 7: capacity above income");
			Assert.That(EconStateCA.HeadroomOpens(P, Read(7624, 200, 6259), 9000), Is.True, "exactly at the 1.25 share");
			Assert.That(EconStateCA.HeadroomOpens(P, Read(7623, 200, 6259), 9000), Is.False, "one credit below it");
			Assert.That(EconStateCA.HeadroomOpens(P, Read(6070, 966, 2340, busy: false), 5471), Is.False, "an idle unit queue is filled first");
			Assert.That(new EconStateMachine().ProducersShort, Is.False, "nothing sampled yet");
		}

		[Test]
		public void TheReadingIsTheSamplesOwnAndTheUnitLimitKeepsTheRowShut()
		{
			var state = RepoFile(Logic + "BaseBuilderQueueManagerCA.EconState01.cs");
			Assert.That(state, Does.Contain("machine.ProducersShort = EconStateCA.HeadroomOpens(policy, reading, now);"), "no second scan and no second rule");

			var rich = RepoFile(Logic + "BaseBuilderQueueManagerCA.RichBank01.cs");
			Assert.That(rich, Does.Contain("baseBuilder.EconMachine.ProducersShort && prodCapUnitBuilder?.IdleAtLimit != true\n\t\t\t&& RichBankCA.HasFirstTwoRefineries(baseBuilder.RefineryCountWithQueued());"), "the second refinery comes first");
			Assert.That(rich, Does.Contain("RichBankCA.Open(prodCapFactoryShort || RichBankIncomeShort, s.OpeningActive, s.EconGrowthOpen, PendingProducers())"));
			Assert.That(rich, Does.Contain(".Bool(\"income_short\", RichBankIncomeShort)"), "the row says which test opened it");
		}
	}
}
