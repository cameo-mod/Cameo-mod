#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;
using Refinery = OpenRA.Mods.Cameo.Traits.BotModules.ExpansionRefineryDefence.Refinery;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class ExpansionRefineryDefenceTest
	{
		static readonly (CPos Cell, int Value)[] Empty = Array.Empty<(CPos, int)>();
		static Refinery R(uint id, bool operational = true) => new(id, new CPos((int)id * 20, 10), new CPos((int)id * 20 + 1, 10), operational);

		[Test]
		public void OnlyOperationalUncoveredObservedThreatRequestsTheDock()
		{
			var state = new ExpansionRefineryDefence();
			var refinery = R(1);
			Assert.That(state.Select(new[] { R(1, false) }, 100, 3000, 10, 600, Empty, _ => 100), Is.Null);
			Assert.That(state.Select(new[] { refinery }, 200, 3000, 10, 600, Empty, _ => 0), Is.Null);
			Assert.That(state.Select(new[] { refinery }, 201, 3000, 10, 600, Empty,
				c => c == refinery.Approach ? 100 : 0)?.Cell, Is.EqualTo(refinery.Approach));
			Assert.That(state.Select(new[] { refinery }, 202, 3000, 10, 600,
				new[] { (refinery.Approach, 600) }, _ => 100), Is.Null);
		}

		[Test]
		public void PerRefineryClaimsAndOperationalWindowAreBounded()
		{
			var state = new ExpansionRefineryDefence();
			var r = R(1);
			Assert.That(state.Select(new[] { r }, 100, 3000, 10, 600, Empty, _ => 1)?.Id, Is.EqualTo(1));
			state.Claimed(1);
			Assert.That(state.Select(new[] { r }, 101, 3000, 10, 600, Empty, _ => 1), Is.Not.Null);
			state.Claimed(1);
			Assert.That(state.Select(new[] { r }, 102, 3000, 10, 600, Empty, _ => 1), Is.Null);
			var next = R(2);
			Assert.That(state.Select(new[] { r, next }, 103, 3000, 10, 600, Empty, _ => 1)?.Id, Is.EqualTo(2));
			Assert.That(state.Select(new[] { r, next }, 3103, 3000, 10, 600, Empty, _ => 1), Is.Null);
		}

		[Test]
		public void DisabledDockDoesNotResetTheOperationalWindow()
		{
			var state = new ExpansionRefineryDefence();
			Assert.That(state.Select(new[] { R(1) }, 100, 10, 10, 600, Empty, _ => 0), Is.Null);
			Assert.That(state.Select(new[] { R(1, false) }, 105, 10, 10, 600, Empty, _ => 1), Is.Null);
			Assert.That(state.Select(new[] { R(1) }, 110, 10, 10, 600, Empty, _ => 1), Is.Null);
		}

		[Test]
		public void MultipleDocksShareTheRefineryClaimBudget()
		{
			var state = new ExpansionRefineryDefence();
			var first = R(1);
			var second = first with { Approach = new CPos(25, 10) };
			var docks = new[] { second, first };
			Assert.That(state.Select(docks, 100, 3000, 10, 600, Empty, c => c == second.Approach ? 1 : 0)?.Cell,
				Is.EqualTo(second.Approach));
			state.Claimed(1);
			state.Claimed(1);
			Assert.That(state.Select(docks, 101, 3000, 10, 600, Empty, _ => 1), Is.Null);
		}

		[Test]
		public void CandidateScanIsBoundedAndRotatesDeterministically()
		{
			var state = new ExpansionRefineryDefence();
			var refs = Enumerable.Range(1, 10).Reverse().Select(i => R((uint)i)).ToArray();
			var calls = 0;
			int Threat(CPos c) { calls++; return c.X == 181 ? 1 : 0; }
			Assert.That(state.Select(refs, 100, 3000, 10, 600, Empty, Threat), Is.Null);
			Assert.That(calls, Is.LessThanOrEqualTo(16));
			Assert.That(state.Select(refs, 101, 3000, 10, 600, Empty, Threat)?.Id, Is.EqualTo(9));
		}
	}
}
