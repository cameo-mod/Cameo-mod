#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class SellBeforeLossPolicyTest
	{
		[Test]
		public void OneBurstAndAStoppedFeintNeverQualify()
		{
			var window = new SellLossWindow();
			window.Observe(0, 1000, 100);
			window.Observe(0, 900, 100);
			window.Observe(0, 800, 100);
			Assert.That(window.TryEstimate(0, 800, out _), Is.False);
			window.Observe(65, 700, 100);
			window.Observe(125, 600, 100);
			Assert.That(window.TryEstimate(125, 600, out var eta), Is.True);
			Assert.That(eta, Is.EqualTo(188));
			Assert.That(window.TryEstimate(151, 600, out _), Is.False);
		}

		[Test]
		public void HealingStartsANewWindow()
		{
			var window = new SellLossWindow();
			window.Observe(0, 1000, 100);
			window.Observe(65, 800, 200);
			window.Observe(125, 850, 1);
			Assert.That(window.TryEstimate(125, 850, out _), Is.False);
		}

		[Test]
		public void UnexplainedSabotageDropCannotInflateCountedDamage()
		{
			var window = new SellLossWindow();
			window.Observe(0, 1000, 5);
			window.Observe(65, 995, 5);
			window.Observe(125, 490, 5);
			Assert.That(window.TryEstimate(125, 490, out var eta), Is.True);
			Assert.That(eta, Is.GreaterThan(SellLossPolicy.MaximumLossTicks));
		}

		[Test]
		public void OnlyArmedNonCarrierSlavesRaiseFriendlyValue()
		{
			Assert.That(SellLossPolicy.TryFriendlyValue(false, false, 5000, out var unarmed), Is.True);
			Assert.That(unarmed, Is.Zero);
			Assert.That(SellLossPolicy.TryFriendlyValue(true, true, 5000, out var slave), Is.True);
			Assert.That(slave, Is.Zero);
			Assert.That(SellLossPolicy.TryFriendlyValue(true, false, 600, out var armed), Is.True);
			Assert.That(armed, Is.EqualTo(600));
			Assert.That(SellLossPolicy.TryFriendlyValue(true, false, 0, out _), Is.False);
		}

		[Test]
		public void FixedSafetyAndLearnedRatioOnlyMakeSellingMoreConservative()
		{
			Assert.That(SellLossPolicy.LossEligible(90, 1000, 200, false), Is.False);
			Assert.That(SellLossPolicy.LossEligible(200, 1000, 150, false), Is.False);
			Assert.That(SellLossPolicy.LossEligible(200, 1000, 500, true), Is.False);
			Assert.That(SellLossPolicy.LossEligible(200, 1000, 200, true), Is.True);
			Assert.That(SellLossPolicy.EnemyDominates(2000, 1000, 200, false), Is.True);
			Assert.That(SellLossPolicy.EnemyDominates(2000, 1000, 200, true), Is.False);
			Assert.That(SellLossPolicy.EnemyDominates(2000, 1000, 400, false), Is.False);
		}

		[Test]
		public void ProtectedAssetsNeverEnterDamageSale()
		{
			Assert.That(SellLossPolicy.DamageProtected(true, false, false, false, false), Is.True);
			Assert.That(SellLossPolicy.DamageProtected(false, true, false, false, false), Is.True);
			Assert.That(SellLossPolicy.DamageProtected(false, false, true, false, false), Is.True);
			Assert.That(SellLossPolicy.DamageProtected(false, false, false, true, false), Is.True);
			Assert.That(SellLossPolicy.DamageProtected(false, false, false, false, true), Is.True);
			Assert.That(SellLossPolicy.DamageProtected(false, false, false, false, false), Is.False);
		}

		[Test]
		public void ThreeConcurrentSalesAndActiveOldSaleStayBounded()
		{
			var budget = new SellLossBudget();
			Assert.That(budget.TryReserve(1, 2000), Is.True);
			Assert.That(budget.TryReserve(1, 2000), Is.False);
			Assert.That(budget.TryReserve(2, 2000), Is.False);
			Assert.That(budget.TryReserve(601, 2000), Is.False);
			// World time can pass while the bot is paused; no active visits means no expiry.
			Assert.That(budget.TryReserve(5000, 2000), Is.False);
			for (var i = 0; i < SellLossBudget.PendingTimeoutTicks - 1; i++)
				Assert.That(budget.AdvancePending(), Is.False);
			Assert.That(budget.AdvancePending(), Is.True);
			budget.FinishPending();
			Assert.That(budget.TryReserve(5000, 5001), Is.False);
			Assert.That(budget.TryReserve(5000, 2000), Is.True);
			budget.AfterLoad(5100);
			Assert.That(budget.TryReserve(5699, 1000), Is.False);
			Assert.That(budget.TryReserve(5700, 1000), Is.True);
		}

		[Test]
		public void FifoQuotientFiveDrainsAMillionAheadBeforeTimeout()
		{
			long ahead = 1000000;
			for (var tick = 0; tick < SellLossBudget.PendingTimeoutTicks && ahead > 0; tick++)
				ahead = 4 * ahead / 5;
			Assert.That(ahead, Is.Zero);
		}
	}
}
