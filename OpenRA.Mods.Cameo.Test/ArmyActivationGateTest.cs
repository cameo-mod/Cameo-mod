#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;
using static OpenRA.Mods.CA.Traits.ArmyActivationGate;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class ArmyActivationGateTest
	{
		sealed class Roles : IBotUnitRoles
		{
			public IReadOnlyDictionary<string, HashSet<string>> RoleMembers { get; } = new Dictionary<string, HashSet<string>>();
			public IReadOnlyDictionary<string, HashSet<string>> ActorRoles => RoleMembers;
			public string PrimaryRoleOf(string actorName) => BotUnitRole.Frontline;
		}

		[Test]
		public void PermutingEnemyRecordsPreservesExactBitsAndWarmRefreshAllocatesNothing()
		{
			var ground = new BitSet<TargetableType>("Ground");
			BotUnitProfile Unit(string name, int cost) => new(name, cost, 100, "None", 50, false, false, ground,
				[new BotWeaponProfile(3.1, WDist.FromCells(4), ground, default, null)]);
			var own = Unit("own", 150);
			var a = new ArmyObservedType(Unit("z", 101), 71);
			var b = new ArmyObservedType(Unit("a", 97), 91);
			var c = new ArmyObservedType(Unit("m", 59), 43);
			var input = new ArmyProjection(20, new ArmyBucket(71, 0, [a], []), new ArmyBucket(134, 0, [b, c], []),
				0, [new(1, own, 90, true)], new Roles(), new HashSet<string>());
			var reversed = input with { Static = input.Static with { SeenTypes = [c, b] } };
			var quote = new BotFightQuote.ArmyExchange(250, 250);
			Assert.That(quote.Refresh(input, 20), Is.True);
			var gain = quote.Gain(own, 2000, 8);
			var baseline = quote.Baseline;
			Assert.That(quote.Refresh(reversed, 20), Is.True);
			Assert.That(quote.Baseline, Is.EqualTo(baseline));
			Assert.That(quote.Gain(own, 2000, 8), Is.EqualTo(gain));

			var start = System.GC.GetAllocatedBytesForCurrentThread();
			var refreshed = quote.Refresh(input, 20);
			var again = quote.Gain(own, 2000, 8);
			var bytes = System.GC.GetAllocatedBytesForCurrentThread() - start;
			Assert.That(refreshed, Is.True);
			Assert.That(again, Is.EqualTo(gain));
			Assert.That(bytes, Is.Zero);
		}

		[Test]
		public void RequireReconciledPerSeatCoverageAndEveryPostWarmupTick()
		{
			var seat = new Coverage(95, 100, 100);
			var tick = new Tick(11, 30000, 4000000, 90000, true, true, 0);
			Assert.That(Pass([seat], 1, [tick with { Number = 10, SlowestCallNs = 9000000 }, tick], 11), Is.True);
			Assert.That(Pass([seat, seat with { Ranked = 94 }], 2, [tick], 11), Is.False);
			Assert.That(Pass([seat with { IndependentEligible = 101 }], 1, [tick], 11), Is.False);
			Assert.That(Pass([seat], 1, [tick], 12), Is.False);
			Assert.That(Pass([seat], 1, [tick with { ArmyNs = 40000 }], 11), Is.False);
			Assert.That(Pass([seat], 1, [tick with { ArmyNs = 150001, SimulationNs = 20000000 }], 11), Is.False);
			Assert.That(Pass([seat], 1, [tick with { SlowestCallNs = 5000000 }], 11), Is.False);
			Assert.That(Pass([seat], 1, [tick with { SharedPool = false }], 11), Is.False);
			Assert.That(Pass([seat], 1, [tick with { RollBytes = 1 }], 11), Is.False);
		}

		[TestCase(false, true, false, true)]
		[TestCase(true, true, true, true)]
		[TestCase(true, true, false, false)]
		[TestCase(true, false, false, true)]
		public void DisabledAblatedClassicOrLegacyRollKeepsOriginalCounter(bool enabled, bool roll, bool ablated, bool generic)
		{
			Assert.That(UnitBuilderBotModuleCA.ArmyEligible(enabled, roll, ablated, generic), Is.False);
			Assert.That(UnitBuilderBotModuleCA.ArmyEligible(true, true, false, true), Is.True);
		}
	}
}
