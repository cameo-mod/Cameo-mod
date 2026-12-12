#region Copyright & License Information
/**
* Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
* This file is part of OpenRA Combined Arms, which is free software.
* It is made available to you under the terms of the GNU General Public License
* as published by the Free Software Foundation, either version 3 of
* the License, or (at your option) any later version. For more information,
* see COPYING.
*/
#endregion

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// R3 (a): the largest-remainder renormaliser of the role-mix targets over the feasible roles.
	[TestFixture]
	public sealed class UnitRoleShareFeasibleTest
	{
		[Test]
		public void TheRoundedSharesSumToExactlyOneHundred()
		{
			var r = DerivedUnitWeights.FeasibleShares(new Dictionary<string, double> { ["a"] = 50, ["b"] = 30, ["c"] = 20 }, _ => true);
			Assert.That(r.Values.Sum(), Is.EqualTo(100));
			Assert.That(r["a"], Is.EqualTo(50));
			Assert.That(r["b"], Is.EqualTo(30));
			Assert.That(r["c"], Is.EqualTo(20));
		}

		[Test]
		public void AnInfeasibleRoleTakesNoTargetAndItsMassGoesToTheOthers()
		{
			var r = DerivedUnitWeights.FeasibleShares(new Dictionary<string, double> { ["a"] = 40, ["b"] = 40, ["c"] = 20 }, role => role != "b");
			Assert.That(r.ContainsKey("b"), Is.False);
			Assert.That(r.Values.Sum(), Is.EqualTo(100));
			Assert.That(r["a"], Is.EqualTo(67));
			Assert.That(r["c"], Is.EqualTo(33));
		}

		[Test]
		public void TheLeftoverUnitGoesToTheLargestFractionThenTheRoleNameOrdinal()
		{
			var r = DerivedUnitWeights.FeasibleShares(new Dictionary<string, double> { ["z"] = 1, ["x"] = 1, ["y"] = 1 }, _ => true);
			Assert.That(r.Values.Sum(), Is.EqualTo(100));
			Assert.That(r["x"], Is.EqualTo(34));
			Assert.That(r["y"], Is.EqualTo(33));
			Assert.That(r["z"], Is.EqualTo(33));
		}

		[Test]
		public void EmptyWhenNoFeasibleRoleHasAPositiveShare()
		{
			Assert.That(DerivedUnitWeights.FeasibleShares(new Dictionary<string, double> { ["a"] = 0, ["b"] = 50 }, role => role == "a"), Is.Empty);
			Assert.That(DerivedUnitWeights.FeasibleShares(new Dictionary<string, double> { ["a"] = 50 }, _ => false), Is.Empty);
		}
	}
}
