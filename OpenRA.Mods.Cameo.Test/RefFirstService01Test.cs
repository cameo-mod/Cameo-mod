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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class RefFirstService01Test
	{
		[TestCase(false, false, false, false)]
		[TestCase(false, true, false, true)]
		[TestCase(true, false, false, true)]
		[TestCase(false, false, true, true)]
		public void BudgetHasAnAdmissionOrCashOnlyProof(bool canStart, bool cashOnly, bool queued, bool expected)
		{
			Assert.That(RefFirstServiceCA.CanLimit(canStart, cashOnly, queued), Is.EqualTo(expected));
		}

		[Test]
		public void SavingStopsAtTheDeadlineAndTheFieldCoolsBeforeRetry()
		{
			Assert.That(RefFirstServiceCA.SavingExpired(100, 849), Is.False);
			Assert.That(RefFirstServiceCA.SavingExpired(100, 850), Is.True);
			var next = 850 + RefFirstServiceCA.RetryTicks(FirstServiceReleaseReason.SavingDeadline);
			Assert.That(next, Is.EqualTo(2350));
			Assert.That(RefFirstServiceCA.CanRetry(next, 2349), Is.False);
			Assert.That(RefFirstServiceCA.CanRetry(next, 2350), Is.True);
		}

		[Test]
		public void ClaimFollowsTheNewItemEvenWithAnOlderItemOfTheSameType()
		{
			var ledger = new BuildingStartLedger();
			var queue = new object();
			var older = new object();
			var paid = new object();
			var refused = new object();
			var accepted = new object();
			var anchor = new CPos(19, 30);
			var field = new RefineryAnchorClaim(anchor, anchor, 4, 1, Array.Empty<CPos>());
			ledger.Begin();
			ledger.Visible(queue, older, "ref");
			ledger.Reserve(refused, queue, "ref", 40, field);
			ledger.Reserve(accepted, queue, "ref", 40, field);
			ledger.Resolve(refused, false, 40);
			ledger.Resolve(accepted, true, 41);

			ledger.Begin();
			ledger.Visible(queue, older, "ref");
			ledger.Visible(queue, paid, "ref");
			Assert.That(ledger.FirstServiceFor(older), Is.Null);
			Assert.That(ledger.FirstServiceFor(paid)?.Anchor, Is.EqualTo(anchor));

			ledger.Begin();
			ledger.Visible(queue, older, "ref");
			ledger.Finish(42, 75, _ => true);
			Assert.That(ledger.FirstServiceFor(paid), Is.Null);
		}
	}
}
