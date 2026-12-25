#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>Retail Cash Bounty on the killer's side: ranks 5, 10 and 20 percent of the victim's cost, enemies only.</summary>
	[TestFixture]
	public sealed class CashBountyTest
	{
		static readonly Dictionary<string, int> Levels = new()
		{
			{ "gla_promotion_cashbounty1", 5 },
			{ "gla_promotion_cashbounty2", 10 },
			{ "gla_promotion_cashbounty", 20 },
		};

		static int Pay(int cost, PlayerRelationship relationship, params string[] owned)
		{
			return CashBountyMath.Amount(cost, CashBountyMath.Percentage(Levels, owned.Contains), relationship);
		}

		[TestCase("gla_promotion_cashbounty1", 45)]
		[TestCase("gla_promotion_cashbounty2", 90)]
		[TestCase("gla_promotion_cashbounty", 180)]
		public void EachRankPaysItsShare(string rank, int expected)
		{
			Assert.That(Pay(900, PlayerRelationship.Enemy, rank), Is.EqualTo(expected));
		}

		[Test]
		public void TheHighestRankCountsOnce()
		{
			Assert.That(Pay(900, PlayerRelationship.Enemy, "gla_promotion_cashbounty1", "gla_promotion_cashbounty2"), Is.EqualTo(90));
			Assert.That(Pay(900, PlayerRelationship.Enemy, Levels.Keys.ToArray()), Is.EqualTo(180));
		}

		[Test]
		public void NoRankNoMoney()
		{
			Assert.That(Pay(900, PlayerRelationship.Enemy), Is.Zero);
		}

		[TestCase(PlayerRelationship.Ally)]
		[TestCase(PlayerRelationship.Neutral)]
		[TestCase(PlayerRelationship.None)]
		public void OnlyEnemiesPay(PlayerRelationship relationship)
		{
			Assert.That(Pay(900, relationship, "gla_promotion_cashbounty"), Is.Zero);
		}

		[Test]
		public void AVictimWithNoCostPaysNothing()
		{
			Assert.That(Pay(0, PlayerRelationship.Enemy, "gla_promotion_cashbounty"), Is.Zero);
		}

		[Test]
		public void RoundsDownAsTheEngineBountyDoes()
		{
			Assert.That(Pay(225, PlayerRelationship.Enemy, "gla_promotion_cashbounty1"), Is.EqualTo(11));
		}
	}
}
