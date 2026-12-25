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

using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>The retail Salvage order (EA CommandXlat.cpp 136-165 canSelectionSalvage, 1816-1829; GameLogicDispatch.cpp 774-786) as GeneralsSalvageOrder reads it.</summary>
	[TestFixture]
	public sealed class SalvageOrderTest
	{
		[Test]
		public void ALiveSalvageCrateIsAccepted()
		{
			Assert.That(GeneralsSalvageOrder.Accepts(true, false, true, false), Is.True);
		}

		[Test]
		public void ATerrainTargetIsRefused()
		{
			// the crate test is evaluated only for an actor target, so a terrain target arrives as targetIsActor false whatever else is passed
			Assert.That(GeneralsSalvageOrder.Accepts(false, false, true, false), Is.False);
		}

		[Test]
		public void AnActorThatIsNotASalvageCrateIsRefused()
		{
			Assert.That(GeneralsSalvageOrder.Accepts(true, false, false, false), Is.False);
		}

		[Test]
		public void ADeadCrateIsRefused()
		{
			Assert.That(GeneralsSalvageOrder.Accepts(true, true, true, false), Is.False);
		}

		[Test]
		public void ForceAttackIsNotASalvageOrder()
		{
			// retail: not TheInGameUI->isInForceAttackMode()
			Assert.That(GeneralsSalvageOrder.Accepts(true, false, true, true), Is.False);
		}

		[Test]
		public void TheSalvageOrderIsAnsweredWithTheVoicePhrase()
		{
			Assert.That(GeneralsSalvageOrder.ChoosePhrase("Salvage", "Salvage"), Is.EqualTo("Salvage"));
			Assert.That(GeneralsSalvageOrder.ChoosePhrase("Salvage", "Collect"), Is.EqualTo("Collect"));
		}

		[TestCase("Move")]
		[TestCase("Stop")]
		[TestCase("Scatter")]
		[TestCase("Attack")]
		[TestCase("")]
		[TestCase(null)]
		public void AnyOtherOrderGetsNoPhrase(string orderString)
		{
			Assert.That(GeneralsSalvageOrder.ChoosePhrase(orderString, "Salvage"), Is.Null);
		}

		[TestCase(null)]
		[TestCase("")]
		public void NoPhraseWhenNoVoiceIsSet(string voice)
		{
			Assert.That(GeneralsSalvageOrder.ChoosePhrase("Salvage", voice), Is.Null);
		}

		[Test]
		public void TheOrderStringIsTheOneTheVoiceToolAndTheCrateUse()
		{
			Assert.That(GeneralsSalvageOrder.OrderId, Is.EqualTo("Salvage"));
		}

		[Test]
		public void TheDefaultsAreTheRetailVoiceKeyAndAPriorityAboveMove()
		{
			var info = new GeneralsSalvageOrderInfo();
			Assert.That(info.Voice, Is.EqualTo("Salvage"));
			Assert.That(info.OrderPriority, Is.GreaterThan(4), "Mobile's Move targeter has priority 4");
			Assert.That(info.Cursor, Is.Not.Empty);
		}
	}
}
