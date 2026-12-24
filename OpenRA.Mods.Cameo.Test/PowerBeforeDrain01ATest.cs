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
using NUnit.Framework;
using OpenRA.GameRules;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class PowerBeforeDrain01ATest
	{
		static PowerInfo Power(int amount)
		{
			var value = new PowerInfo();
			typeof(PowerInfo).GetField(nameof(PowerInfo.Amount)).SetValue(value, amount);
			return value;
		}

		static ValuedInfo Price(int amount)
		{
			var value = new ValuedInfo();
			typeof(ValuedInfo).GetField(nameof(ValuedInfo.Cost)).SetValue(value, amount);
			return value;
		}

		[Test]
		public void UnitOnlySupplyIsNotRankedAndBuildingRankUsesPowerPerCredit()
		{
			var actors = new Dictionary<string, ActorInfo>(StringComparer.Ordinal)
			{
				["unit"] = new ActorInfo("unit", Power(200), Price(100), new BuildableInfo()),
				["cheap"] = new ActorInfo("cheap", new BuildingInfo(), Power(200), Price(100), new BuildableInfo()),
				["dear"] = new ActorInfo("dear", new BuildingInfo(), Power(200), Price(200), new BuildableInfo())
			};
			var rules = new Ruleset(actors, new Dictionary<string, WeaponInfo>(), null, null, null, null, null, null);
			var rank = PowerBeforeDrain01ARank.AtLoad(rules);
			Assert.That(rank.ContainsKey("unit"), Is.False);
			Assert.That(rank["cheap"], Is.LessThan(rank["dear"]));
		}

		[Test]
		public void LimitedPlantsAreUnknownForThisSlice()
		{
			Assert.That(PowerBeforeDrain01APick.AllowedLimit(0), Is.True);
			Assert.That(PowerBeforeDrain01APick.AllowedLimit(1), Is.False);
			Assert.That(PowerBeforeDrain01APick.AllowedLimit(-1), Is.False);
		}

		[Test]
		public void RoboticsExampleHasAnUnmetFloor()
		{
			Assert.That(PowerArbiter.HardFloorTarget(595, 1200, 200), Is.EqualTo(795));
			var shortage = !PowerArbiter.HardFloorAdmits(600, 595, 0, 0, 1200, 200);
			Assert.That(shortage, Is.True);
			Assert.That(PowerBeforeDrain01A.OfferPlant(shortage, true, true, true), Is.True);
			Assert.That(PowerBeforeDrain01A.OfferPlant(shortage, false, true, true), Is.False);
		}

		[Test]
		public void ProgressivePlantRequiresNoUpfrontCash()
		{
			Assert.That(CashLedger.AdmitWithoutSaving(false, 0, 500), Is.True);
			Assert.That(CashLedger.AdmitWithoutSaving(true, 0, 500), Is.False);
		}

		[Test]
		public void OnlyProgressiveLiveUnpausedHeadGetsPowerCredit()
		{
			Assert.That(PowerBeforeDrain01A.CreditProgressivePowerHead(true, true, true, false, false, true, 200, 0), Is.True);
			Assert.That(PowerBeforeDrain01A.CreditProgressivePowerHead(false, true, true, false, false, true, 200, 0), Is.False);
			Assert.That(PowerBeforeDrain01A.CreditProgressivePowerHead(true, false, true, false, false, true, 200, 0), Is.False);
			Assert.That(PowerBeforeDrain01A.CreditProgressivePowerHead(true, true, true, true, false, true, 200, 0), Is.False);
			Assert.That(PowerBeforeDrain01A.CreditProgressivePowerHead(true, true, true, false, true, true, 200, 0), Is.False);
			Assert.That(PowerBeforeDrain01A.CreditProgressivePowerHead(true, true, true, false, false, false, 200, 0), Is.False);
		}

		[Test]
		public void HoldExemptsOnlyRefineryNoYardMcvAndArmedDefence()
		{
			Assert.That(PowerBeforeDrain01A.HoldZero(true, false, false, false, 0, 0), Is.True);
			Assert.That(PowerBeforeDrain01A.HoldZero(false, false, false, false, 0, 0), Is.False);
			Assert.That(PowerBeforeDrain01A.HoldZero(true, true, false, false, 0, 0), Is.False);
			Assert.That(PowerBeforeDrain01A.HoldZero(true, false, true, false, 0, 0), Is.False);
			Assert.That(PowerBeforeDrain01A.HoldZero(true, false, false, true, 0, 0), Is.False);
			Assert.That(PowerBeforeDrain01A.HoldZero(true, false, false, false, 200, 0), Is.False);
		}

		[Test]
		public void LostOrdersKeepRetryingWithoutRenewingTheHold()
		{
			var state = new PowerBeforeDrain01AHold();
			state.Observe(true, true, false);
			Assert.That(state.Hold(0), Is.True);
			Assert.That(state.MayIssue(0), Is.True);
			state.NoteIssue(0);
			Assert.That(state.MayIssue(200), Is.False);
			Assert.That(state.Hold(749), Is.True);
			Assert.That(state.Hold(750), Is.False);
			Assert.That(state.MayIssue(750), Is.True);
			state.NoteIssue(750);
			Assert.That(state.MayIssue(1499), Is.False);
			Assert.That(state.MayIssue(1500), Is.True);
			Assert.That(state.Hold(1500), Is.False);
			state.NoteIssue(1512);
			Assert.That(state.MayIssue(2261), Is.False);
			Assert.That(state.MayIssue(2262), Is.True);
			Assert.That(state.Hold(2262), Is.False);
		}

		[TestCase(false, true, false)]
		[TestCase(true, false, false)]
		[TestCase(true, true, true)]
		public void EndingConditionResetsEpisode(bool shortage, bool candidate, bool visible)
		{
			var state = new PowerBeforeDrain01AHold();
			state.Observe(true, true, false);
			state.Hold(0);
			state.NoteIssue(0);
			state.Observe(shortage, candidate, visible);
			Assert.That(state.Hold(200), Is.True);
			Assert.That(state.MayIssue(200), Is.True);
		}
	}
}
