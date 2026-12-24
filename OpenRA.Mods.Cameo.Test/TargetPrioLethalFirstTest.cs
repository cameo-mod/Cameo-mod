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
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class TargetPrioLethalFirstTest
	{
		static TargetPrioAllocator Make(params int[] shots)
		{
			var a = new TargetPrioAllocator { Horizon = 40, SubsetSearch = true, LethalFirst = true };
			a.Reset(shots.Length, 2);
			a.Need[0] = 100;
			a.Strength[0] = 100;
			for (var i = 0; i < shots.Length; i++)
			{
				a.ShooterId[i] = (uint)(i + 1);
				a.Impact[TargetPrioAllocator.Pair(i, 0)] = 0;
				a.Impact[TargetPrioAllocator.Pair(i, 1)] = 0;
				a.Volley[TargetPrioAllocator.Pair(i, 0)] = shots[i];
			}

			return a;
		}

		[TestCase(true, 0)]
		[TestCase(false, 1)]
		public void LethalBeforeHighStrengthPartial(bool enabled, int expected)
		{
			var a = Make(100);
			a.LethalFirst = enabled;
			a.Strength[1] = 100000;
			a.Need[1] = 101;
			a.Volley[TargetPrioAllocator.Pair(0, 1)] = 100;
			a.Plan();
			Assert.That(a.Assigned[0], Is.EqualTo(expected));
		}

		[Test]
		public void SpareVolleyMovesToDisjointRemainder()
		{
			var a = Make(90, 60, 40);
			a.Need[1] = 200;
			a.Volley[TargetPrioAllocator.Pair(0, 1)] = 90;
			a.Plan();
			Assert.That(a.Assigned[..3], Is.EqualTo(new[] { 1, 0, 0 }));
			Assert.That(a.Approximate, Is.False);
		}

		[TestCase(40, 0)]
		[TestCase(41, -1)]
		public void ThirteenthFillerMustBeInHorizon(int impact, int expected)
		{
			var a = Make(90, 90, 90, 90, 90, 90, 90, 90, 90, 90, 90, 90, 10);
			a.Impact[TargetPrioAllocator.Pair(12, 0)] = impact;
			a.Plan();
			Assert.That(a.Assigned[12], Is.EqualTo(expected));
			Assert.That(a.Assigned[0], Is.Zero);
			Assert.That(a.Approximate, Is.False);
		}

		[Test]
		public void EqualExcessUsesLowestSortedIds()
		{
			var a = Make(90, 10, 60, 40);
			a.ShooterId[2] = 0;
			a.Plan();
			Assert.That(a.Assigned[..4], Is.EqualTo(new[] { -1, -1, 0, 0 }));
		}

		[Test]
		public void ExhaustionPreservesLegalIncumbent()
		{
			var a = Make(90, 60, 40);
			a.SubsetStepBudget = 1;
			a.Plan();
			Assert.That(a.SubsetSteps, Is.EqualTo(1));
			Assert.That(a.Approximate, Is.True);
			Assert.That(a.State[0], Is.EqualTo(TargetPrioTargetState.Covered));
		}

		[TestCase(true, 60)]
		[TestCase(false, 0)]
		public void SameTickRecallRetainsOnlyLaunches(bool launched, int expected)
		{
			var ledger = new TargetPrioLedger();
			ledger.Reserve(1, 1, 8, 60, 15);
			ledger.Reserve(1, 2, 8, 40, 15);
			if (launched)
				ledger.RecordShot(1, 8, 60, 10, 5, 10);
			var manager = typeof(SquadManagerBotModuleCA);
			var type = manager.Assembly.GetType("OpenRA.Mods.CA.Traits.TargetPrioSquadState", true);
			var state = Activator.CreateInstance(type, true);
			var queued = (Order)RuntimeHelpers.GetUninitializedObject(typeof(Order));
			var shooter = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			type.GetField("Seq").SetValue(state, 1);
			type.GetField("Pending").SetValue(state, new Dictionary<Actor, Order> { [shooter] = queued });
			Assert.That(SquadManagerBotModuleCA.TpWithdrawn(queued), Is.False);
			manager.GetMethod("CancelQueued", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new[] { state, ledger });
			Assert.That(SquadManagerBotModuleCA.TpWithdrawn(queued), Is.True);
			Assert.That(ledger.Reserved(8, 2, 10, 1), Is.Zero);
			Assert.That(ledger.InFlight(8), Is.EqualTo(expected));
		}
	}
}
