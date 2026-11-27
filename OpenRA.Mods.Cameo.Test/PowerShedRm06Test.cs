#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// RM-06 PowerShed: four pins on the pure decision helpers (class order, keep-one order, the busy-production cash gate,
	// and the re-enable rule that stops the 75-tick cycle). Written with the code.
	[TestFixture]
	public class PowerShedRm06Test
	{
		static PowerShedBotModule.ShedCandidate Bay(int gain, params string[] queues) => new(true, true, true, gain, Array.Empty<string>(), queues);

		static PowerShedBotModule.ShedCandidate Provider(int gain, string prerequisite) => new(true, true, true, gain, new[] { prerequisite }, Array.Empty<string>());

		static PowerShedBotModule.ShedCandidate Farm(int gain) => new(true, true, true, gain, Array.Empty<string>(), Array.Empty<string>());

		static PowerShedBotModule.ShedCandidate Off(PowerShedBotModule.ShedCandidate c) => c with { Powered = false };

		static readonly string[] RulingOrderKeys =
		{
			"support_idle", "defence_idle", "production_idle", "production_busy_lowcash", "superweapon",
			"defence_armed", "passive_income", "tech_idle", "tech_busy",
		};

		[Test]
		public void ClassOrderIsTheRulingOrder()
		{
			var parsed = RulingOrderKeys.Select(k => PowerShedBotModule.ParseClass(k)).ToArray();
			Assert.That(parsed.All(c => c.HasValue), Is.True, "every ruling key must parse");
			Assert.That(parsed.Select(c => c.Value).ToArray(), Is.EqualTo(new[]
			{
				PowerShedBotModule.ShedClass.SupportIdle,
				PowerShedBotModule.ShedClass.DefenceIdle,
				PowerShedBotModule.ShedClass.ProductionIdle,
				PowerShedBotModule.ShedClass.ProductionBusyLowCash,
				PowerShedBotModule.ShedClass.Superweapon,
				PowerShedBotModule.ShedClass.DefenceArmed,
				PowerShedBotModule.ShedClass.PassiveIncome,
				PowerShedBotModule.ShedClass.TechIdle,
				PowerShedBotModule.ShedClass.TechBusy,
			}));

			Assert.That(PowerShedBotModule.ParseClass("unknown_key"), Is.Null, "unknown keys are ignored, not shed");
		}

		[Test]
		public void KeepOneShedsDuplicatesFirstAndTheLastActiveHostLast()
		{
			// (name, last powered host of an active queue type, duplicate host of a queue type, gain)
			var hosts = new[]
			{
				(Name: "sole_active", LastActive: true, Duplicate: false, Gain: 50),
				(Name: "idle_dup", LastActive: false, Duplicate: true, Gain: 10),
				(Name: "idle_single", LastActive: false, Duplicate: false, Gain: 80),
			};

			var ordered = PowerShedBotModule.SortKeepOne(hosts, h => h.LastActive, h => h.Duplicate, h => h.Gain)
				.Select(h => h.Name).ToArray();

			Assert.That(ordered, Is.EqualTo(new[] { "idle_dup", "idle_single", "sole_active" }),
				"duplicates go first, then highest gain, and the last active host goes last");
		}

		[Test]
		public void BusyProductionCashGateIsStrictlyBelowCeiling()
		{
			Assert.That(PowerShedBotModule.CashGateOpen(999, 1000), Is.True, "cash 999 < 1000: busy production may be shed");
			Assert.That(PowerShedBotModule.CashGateOpen(1000, 1000), Is.False, "cash 1000 is not below 1000: keep busy production on");
			Assert.That(PowerShedBotModule.CashGateOpen(1500, 1000), Is.False);
		}

		[Test]
		public void DefenceReenableOnlyWhenClasses1To5CoverTheDeficit()
		{
			// Passive income: a balance still negative after classes 1-6 sheds ALL passive income as one block; a balance of 0 or more keeps it on.
			Assert.That(PowerShedBotModule.PassiveBlockRequired(-40), Is.True, "deficit remains after classes 1-6: all passive income is shed");
			Assert.That(PowerShedBotModule.PassiveBlockRequired(0), Is.False, "balance 0 or more: passive income stays on");
			Assert.That(PowerShedBotModule.PassiveBlockRequired(25), Is.False);

			// excess -300 (deficit), defence drains 100: after re-enable the deficit is 400.
			Assert.That(PowerShedBotModule.ShouldRestoreDefence(excess: -300, freed: 100, coverCapacity: 150), Is.False,
				"150 of cover cannot cover 400: the defence stays shed (no 75-tick cycle)");
			Assert.That(PowerShedBotModule.ShouldRestoreDefence(excess: -300, freed: 100, coverCapacity: 400), Is.True,
				"400 of cover covers the deficit left after re-enable");
			Assert.That(PowerShedBotModule.ShouldRestoreDefence(excess: 150, freed: 100, coverCapacity: 0), Is.True,
				"surplus 150 stays a surplus (50) after re-enable: no cover needed");
		}

		[Test]
		public void TwoRadarsWithAnActiveUpgradeShedOneRadarAndKeepTheOther()
		{
			// Prerequisite keep-one: 2 powered radars, an active upgrade needs radar. One radar may be shed; the last one stays.
			Assert.That(PowerShedBotModule.ProvidersShedFromPool(2, neededByActiveItem: true), Is.EqualTo(1),
				"one of the two radars is shed");
			Assert.That(PowerShedBotModule.ProvidersShedFromPool(1, neededByActiveItem: true), Is.EqualTo(0),
				"the last powered radar is protected");
			Assert.That(PowerShedBotModule.ProvidersShedFromPool(2, neededByActiveItem: false), Is.EqualTo(2),
				"no active item needs radar: both may be shed");
		}

		[Test]
		public void EventCacheRecomputesWhileSomethingIsShedOrTheBalanceIsNegative()
		{
			// Nothing changed, nothing shed, balance 0: no recompute.
			Assert.That(PowerShedBotModule.NeedsRecompute(false, false, false, 0, 0), Is.False);
			// A shed blocked by hysteresis, the cap or the cash gate is retried without a new event.
			Assert.That(PowerShedBotModule.NeedsRecompute(false, false, false, 1, 0), Is.True);
			Assert.That(PowerShedBotModule.NeedsRecompute(false, false, false, 0, -40), Is.True, "deficit");
			Assert.That(PowerShedBotModule.NeedsRecompute(true, false, false, 0, 0), Is.True, "damage");
			Assert.That(PowerShedBotModule.NeedsRecompute(false, true, false, 0, 0), Is.True, "power change");
			Assert.That(PowerShedBotModule.NeedsRecompute(false, false, true, 0, 0), Is.True, "building change");
		}

		[Test]
		public void PrerequisiteProvidersAreProtectedUntilTheTechClasses()
		{
			// A sole barracks that queued infantry needs is not shed at class 4 (production_busy_lowcash).
			Assert.That(PowerShedBotModule.ProtectedUntilTech(PowerShedBotModule.ShedClass.ProductionBusyLowCash), Is.True);
			Assert.That(PowerShedBotModule.ProtectedUntilTech(PowerShedBotModule.ShedClass.PassiveIncome), Is.True);
			Assert.That(PowerShedBotModule.ProtectedUntilTech(PowerShedBotModule.ShedClass.TechIdle), Is.False);
			Assert.That(PowerShedBotModule.ProtectedUntilTech(PowerShedBotModule.ShedClass.TechBusy), Is.False);
		}

		[Test]
		public void PassiveBlockKeepsTheLastPoweredActiveHost()
		{
			// Passive keep-one: 0 = the building hosts no active queue type, so it may be shed.
			Assert.That(PowerShedBotModule.KeepsLastActiveHost(PowerShedBotModule.ShedClass.PassiveIncome, 0), Is.False, "no active queue type: not deferred");
			Assert.That(PowerShedBotModule.KeepOneClass(PowerShedBotModule.ShedClass.PassiveIncome), Is.True, "the passive block uses keep-one");
			Assert.That(PowerShedBotModule.KeepsLastActiveHost(PowerShedBotModule.ShedClass.ProductionIdle, 1), Is.False, "not a keep-one class");
			// 1 = it is the last powered host of an active queue type: kept.
			Assert.That(PowerShedBotModule.KeepsLastActiveHost(PowerShedBotModule.ShedClass.PassiveIncome, 1), Is.True, "the last powered host of an active queue type is deferred");
			// 2 or more = another powered host of that type remains: it may be shed.
			Assert.That(PowerShedBotModule.KeepsLastActiveHost(PowerShedBotModule.ShedClass.PassiveIncome, 2), Is.False, "a second powered host may be shed");
			Assert.That(PowerShedBotModule.KeepsLastActiveHost(PowerShedBotModule.ShedClass.PassiveIncome, 3), Is.False);
		}

		[Test]
		public void OneBayWithAnActiveVehicleQueueStaysPoweredThroughClassSeven()
		{
			var rows = new[] { Bay(50, "Vehicle") };
			var block = PowerShedBotModule.SelectPassiveBlock(rows, -100);
			Assert.That(block.Shed, Is.Empty, "the last powered Vehicle host is not shed by the passive block");
			Assert.That(block.Deferred, Is.EqualTo(new[] { 0 }));
			Assert.That(block.Excess, Is.EqualTo(-100));
		}

		[Test]
		public void TwoBaysOnOneActiveVehicleQueueShedOneAndKeepTheOther()
		{
			var rows = new[] { Bay(50, "Vehicle"), Bay(50, "Vehicle") };
			var block = PowerShedBotModule.SelectPassiveBlock(rows, -100);
			Assert.That(block.Shed, Is.EqualTo(new[] { 0 }), "the first bay goes: a second powered host remains");
			Assert.That(block.Deferred, Is.EqualTo(new[] { 1 }), "the second bay is now the last host and is deferred");
			Assert.That(block.Excess, Is.EqualTo(-50));
		}

		[Test]
		public void ThePassiveBlockShedsTheRestAndTheDeferredBayGoesLastInTheFinalPass()
		{
			var rows = new[] { Bay(50, "Vehicle"), Bay(50, "Vehicle"), Farm(30) };
			var block = PowerShedBotModule.SelectPassiveBlock(rows, -100);
			Assert.That(block.Shed, Is.EqualTo(new[] { 0, 2 }), "the first bay and the passive farm are shed by the block");
			Assert.That(block.Deferred, Is.EqualTo(new[] { 1 }));
			Assert.That(block.Excess, Is.EqualTo(-20));

			// After the tech classes: bay 0 and the farm are off. The deficit remains, so the deferred bay goes in the final pass.
			var after = new[] { Off(rows[0]), rows[1], Off(rows[2]) };
			var final = PowerShedBotModule.SelectDeferredShed(after, block.Deferred, block.Excess, 10);
			Assert.That(final.Shed, Is.EqualTo(new[] { 1 }));
			Assert.That(final.Excess, Is.EqualTo(30));
		}

		[Test]
		public void TheFinalPassDoesNothingWithoutADeficitOrBudget()
		{
			var rows = new[] { Bay(50, "Vehicle") };
			Assert.That(PowerShedBotModule.SelectPassiveBlock(rows, 0).Deferred, Is.Empty, "no deficit: the passive block does not run");
			Assert.That(PowerShedBotModule.SelectDeferredShed(rows, new[] { 0 }, 0, 10).Shed, Is.Empty, "balance 0: nothing to cover");
			Assert.That(PowerShedBotModule.SelectDeferredShed(rows, new[] { 0 }, -20, 0).Shed, Is.Empty, "order budget exhausted");
		}

		[Test]
		public void TwoIdleBaysThatShareANeededPrerequisiteShedOneAndKeepTheOther()
		{
			// Two idle providers of vehicleproduction, which an active item needs. The second is the last powered provider once the first is shed.
			var rows = new[] { Provider(50, "vehicleproduction"), Provider(50, "vehicleproduction") };
			var providers = new Dictionary<string, int> { ["vehicleproduction"] = 2 };
			var block = PowerShedBotModule.SelectPassiveBlock(rows, -100, providers);
			Assert.That(block.Shed, Is.EqualTo(new[] { 0 }), "the first bay goes; the second is protected after the first is shed");
			Assert.That(block.Deferred, Is.Empty, "protection is not a keep-one deferral");
			Assert.That(block.Excess, Is.EqualTo(-50));
		}

		// RM-06 restore crash (exception-2026-11-27T100337Z, PowerShedBotModule.ProviderRestored): a ProvidesPrerequisite with no name
		// reached poweredProviders[null] on the restore path (ArgumentNullException at tick 9549). The census skips such a trait, so every
		// counter must skip it too. Source pin: the instance counters run on the live game, which the pure helpers cannot reach.
		[Test]
		public void AProvidesPrerequisiteWithNoNameNeverReachesACounterKey()
		{
			var source = System.IO.File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "source", "mods", "Cameo", "Traits", "BotModules", "PowerShed", "PowerShedBotModule.cs")).Replace("\r\n", "\n");
			Assert.That(source, Does.Contain("static bool CountsAsProvider(ProvidesPrerequisite p) => !p.IsTraitDisabled && !string.IsNullOrEmpty(p.Info.Prerequisite);"));
			Assert.That(source, Does.Contain("foreach (var p in a.TraitsImplementing<ProvidesPrerequisite>().Where(CountsAsProvider))"), "ProviderRestored counts only named providers");
			Assert.That(source, Does.Contain("foreach (var p in a.TraitsImplementing<ProvidesPrerequisite>().Where(p => CountsAsProvider(p) && poweredProviders.ContainsKey(p.Info.Prerequisite)))"), "ProviderShed counts only named providers");
			Assert.That(source, Does.Contain("a.TraitsImplementing<ProvidesPrerequisite>().Any(p => CountsAsProvider(p) && poweredProviders.GetValueOrDefault(p.Info.Prerequisite) > 1)"), "DuplicateProvider counts only named providers");
			Assert.That(source, Does.Not.Contain("Where(p => !p.IsTraitDisabled))"), "no unguarded provider loop remains");
		}
	}
}
