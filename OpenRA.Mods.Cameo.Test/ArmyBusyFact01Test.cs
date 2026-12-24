#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class ArmyBusyFact01Test
	{
		static readonly ArmyBusyRule.Bars Bars = new(500, 1500, 300, 30, 300, 12);
		static readonly ArmyBusyRule.Top Group = new(4, new CPos(20, 20), 1500, 0);

		[Test]
		public void OwnerSharesDoNotMixOrDependOnGroupLogLimit()
		{
			var parts = new ArmyBusyParts();
			parts.Add(5, 1, 8, new CPos(19, 20), 900);
			parts.Add(5, 2, 1, new CPos(21, 21), 7000);
			parts.Add(5, 1, 4, new CPos(21, 20), 600);
			parts.Add(0, 1, 9, default, 1500);
			parts.Finish(0);
			Assert.That(parts.For(1), Is.EqualTo(Group));
			Assert.That(parts.For(2).Value, Is.EqualTo(7000));
			parts.Clear();
			Assert.That(parts.For(1).Value, Is.Zero);
		}

		[TestCase(0, 1500, 900, false)]
		[TestCase(3001, 1500, 900, false)]
		[TestCase(2000, 1499, 900, false)]
		[TestCase(3000, 1500, 449, false)]
		[TestCase(3000, 1500, 450, true)]
		public void Thresholds(int remembered, int value, int friendly, bool expected)
		{
			var state = ArmyBusyRule.Step(default, Group with { Value = value }, remembered, friendly, 0, Bars);
			Assert.That(state.Fact.HasValue, Is.EqualTo(expected));
		}

		[Test]
		public void AgedReadsExpireWithoutWaitingForSnapshot()
		{
			var state = ArmyBusyRule.Step(default, Group, 3000, 450, 0, Bars);
			var aged = ArmyBusyRule.Step(state, default, 3000, 0, 150, Bars);
			Assert.That(ArmyBusyRule.Read(aged, 300, 300, out var fact), Is.True);
			Assert.That(fact.Age, Is.EqualTo(300));
			Assert.That(fact.SharePermille, Is.EqualTo(500));
			Assert.That(ArmyBusyRule.Read(aged, 301, 300, out _), Is.False);
			Assert.That(ArmyBusyRule.Step(aged, default, 0, 0, 300, Bars).Fact, Is.Null);
			Assert.That(ArmyBusyRule.Step(aged, default, 3000, 0, 301, Bars).Fact, Is.Null);
		}

		[Test]
		public void FixedHoldPointAndChangingWitness()
		{
			var start = ArmyBusyRule.Step(default, Group, 3000, 0, 0, Bars);
			var mid = ArmyBusyRule.Step(start, Group with { Seen = 150, Cell = new CPos(28, 20) }, 3000, 0, 150, Bars);
			var drift = ArmyBusyRule.Step(mid, Group with { Seen = 300, Cell = new CPos(36, 20) }, 3000, 0, 300, Bars);
			Assert.That(drift.Fact, Is.Null);
			var held = ArmyBusyRule.Step(mid, Group with { Seen = 300 }, 3000, 0, 300, Bars);
			Assert.That(held.Fact.Value.Contact, Is.False);
			Assert.That(held.Fact.Value.SinceTick, Is.EqualTo(300));
			var next = ArmyBusyRule.Step(held, Group with { Seen = 450, Witness = 6 }, 3000, 600, 450, Bars);
			Assert.That(next.Fact.Value.SinceTick, Is.EqualTo(450));
			Assert.That(next.Fact.Value.Contact, Is.True);
		}
	}
}
