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
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// E4 ONE FIGHT QUOTE (design 02 section 2.8, as corrected by addendum 03): the pure maths only. Nothing reads it yet; the flag FightQuoteOne is E4-b.
	[TestFixture]
	public sealed class E4FightQuote01Test
	{
		// Addendum 03, the five cases. The caller splits every record: an army record is mobile, a defence record is static; the remembered army
		// excludes defences, so a defence is counted once.
		[Test]
		public void ADefenceInTheRegionInFogIsCountedOnceAsStatic()
		{
			Assert.That(BotFightQuote.EnemyAt(seenMobile: 0, rememberedMobile: 0, seenStatic: 0, rememberedStatic: 400, unlocated: 0, unlocatedPermille: 500),
				Is.EqualTo(400), "the remembered defence is static only; the region's army value leaves defences out, so mobile adds nothing");
		}

		[Test]
		public void TheSameDefenceInViewIsStillCountedOnce()
		{
			Assert.That(BotFightQuote.EnemyAt(seenMobile: 0, rememberedMobile: 0, seenStatic: 400, rememberedStatic: 400, unlocated: 0, unlocatedPermille: 500),
				Is.EqualTo(400), "seen and remembered are the same defence: the larger view, not the sum");
		}

		[Test]
		public void ADefenceInTheNextRegionWithinReachIsCountedAsStaticAlongsideTheArmy()
		{
			Assert.That(BotFightQuote.EnemyAt(seenMobile: 300, rememberedMobile: 0, seenStatic: 0, rememberedStatic: 400, unlocated: 0, unlocatedPermille: 500),
				Is.EqualTo(700), "the defence inside the radius counts whatever region it sits in; the army seen now adds to it");
		}

		[Test]
		public void AnArmySeenNowAndTheSameArmyRememberedInTheRegionAreCountedOnce()
		{
			Assert.That(BotFightQuote.EnemyAt(seenMobile: 300, rememberedMobile: 300, seenStatic: 0, rememberedStatic: 0, unlocated: 0, unlocatedPermille: 500),
				Is.EqualTo(300), "mobile is the larger of seen now and remembered army, not the sum");
		}

		[Test]
		public void ASeenArmyPlusAFoggedDefenceAreBothCounted()
		{
			Assert.That(BotFightQuote.EnemyAt(seenMobile: 300, rememberedMobile: 0, seenStatic: 0, rememberedStatic: 400, unlocated: 0, unlocatedPermille: 500),
				Is.EqualTo(700), "mobile + static: the case the old single max lost");
		}

		// The unlocated share adds on top at the learned permille.
		[Test]
		public void TheUnlocatedShareAddsOnTopAtTheLearnedPermille()
		{
			Assert.That(BotFightQuote.EnemyAt(seenMobile: 800, rememberedMobile: 500, seenStatic: 0, rememberedStatic: 300, unlocated: 1000, unlocatedPermille: 500),
				Is.EqualTo(800 + 300 + 500), "mobile max(800, 500) = 800; static 300; the unlocated 1000 at 500 per mille adds 500");
		}

		// Negative inputs count as 0; the permille is clamped to 0..1000.
		[Test]
		public void NegativeInputsCountAsZeroAndThePermilleIsClamped()
		{
			Assert.That(BotFightQuote.EnemyAt(-5, -7, -9, -11, -13, 500), Is.EqualTo(0));
			Assert.That(BotFightQuote.EnemyAt(0, 0, 0, 0, 1000, 5000), Is.EqualTo(1000), "a permille above 1000 is clamped to the plain share");
			Assert.That(BotFightQuote.EnemyAt(0, 0, 0, 0, 1000, -3), Is.EqualTo(0), "a permille below 0 is clamped to none");
		}

		// Quote = own x 1000 / enemy, capped; an empty enemy gives the cap for own value above 0, and 0 for nothing.
		[Test]
		public void QuoteIsOwnPerMilleOfTheEnemyWithTheCapAndTheEmptyEnemyRules()
		{
			Assert.That(BotFightQuote.Quote(ownValue: 1220, enemyAt: 1000), Is.EqualTo(1220));
			Assert.That(BotFightQuote.Quote(ownValue: 500, enemyAt: 0), Is.EqualTo(BotFightQuote.QuoteCap));
			Assert.That(BotFightQuote.Quote(ownValue: 0, enemyAt: 0), Is.EqualTo(0));
			Assert.That(BotFightQuote.Quote(ownValue: long.MaxValue / 2000, enemyAt: 1), Is.EqualTo(BotFightQuote.QuoteCap), "a huge quote is capped");
		}

				// Addendum 03, Fable point 3: one defence clause. A static defence is a building with an attack trait or a defence target type.
		[Test]
		public void TheDefenceClauseIsABuildingWithAnAttackOrADefenceTargetType()
		{
			Assert.That(BotDefenceTest.IsStaticDefence(isBuilding: false, hasAttackBase: true, targetsDefence: true), Is.False, "a unit is never a static defence");
			Assert.That(BotDefenceTest.IsStaticDefence(isBuilding: true, hasAttackBase: false, targetsDefence: false), Is.False);
			Assert.That(BotDefenceTest.IsStaticDefence(isBuilding: true, hasAttackBase: true, targetsDefence: false), Is.True);
			Assert.That(BotDefenceTest.IsStaticDefence(isBuilding: true, hasAttackBase: false, targetsDefence: true), Is.True);
		}

		// Addendum 03, Fable point 1: a provider that cannot split its value reports the whole value in the army-only read (a scout mark is the mobile side).
		[Test]
		public void AScoutMarkAloneIsTheWholeMobileSide()
		{
			Assert.That(new IBotRegionThreatProvider[] { new WholeValueStub { Mark = 700 } }.MergedArmyThreatAt(default), Is.EqualTo(700));
		}

		// A provider with nothing to say keeps the interface default 0 and stays out of the army-only read.
		[Test]
		public void AProviderWithNothingToSayStaysOutOfTheArmyRead()
		{
			Assert.That(new IBotRegionThreatProvider[] { new SumOnlyStub { Threat = 500 } }.MergedArmyThreatAt(default), Is.EqualTo(0));
		}

		sealed class WholeValueStub : IBotRegionThreatProvider
		{
			public int Mark;
			public int RememberedEnemyThreatAt(CPos cell) => Mark;
			public int RememberedArmyThreatAt(CPos cell) => Mark;
		}

		sealed class SumOnlyStub : IBotRegionThreatProvider
		{
			public int Threat;
			public int RememberedEnemyThreatAt(CPos cell) => Threat;
		}

		// N5: the army-only merge has the same edge cases as the existing merge: no providers, a null element, and a disabled provider (it contributes 0).
		[Test]
		public void TheArmyOnlyMergeIgnoresNothingButTheDisabledAndTheNull()
		{
			Assert.That(System.Array.Empty<IBotRegionThreatProvider>().MergedArmyThreatAt(default), Is.EqualTo(0), "no providers");
			Assert.That(new IBotRegionThreatProvider[] { null }.MergedArmyThreatAt(default), Is.EqualTo(0), "a null provider contributes 0");
			Assert.That(new IBotRegionThreatProvider[] { new DisabledArmyStub { Army = 900 } }.MergedArmyThreatAt(default), Is.EqualTo(0), "a disabled provider is ignored");
			Assert.That(new IBotRegionThreatProvider[] { new DisabledArmyStub { Army = 900 }, new WholeValueStub { Mark = 700 } }.MergedArmyThreatAt(default), Is.EqualTo(700),
				"the disabled 900 does not win; the enabled 700 does");
		}

		sealed class DisabledArmyStub : IBotRegionThreatProvider, IDisabledTrait
		{
			public int Army;
			public bool IsTraitDisabled => true;
			public int RememberedEnemyThreatAt(CPos cell) => Army;
			public int RememberedArmyThreatAt(CPos cell) => Army;
		}

		// The learned knob: the name, prior 500 and bounds 0-1000 (design 2.8 and section 4).
		[Test]
		public void TheUnlocatedShareKnobHasItsPriorAndBounds()
		{
			Assert.That(BotFightQuote.FightUnlocatedKnob, Is.EqualTo("est.fight_unlocated_permille"));
			Assert.That(BotFightQuote.FightUnlocatedPrior, Is.EqualTo(500));
			Assert.That(BotFightQuote.MinFightUnlocated, Is.EqualTo(0));
			Assert.That(BotFightQuote.MaxFightUnlocated, Is.EqualTo(1000));
		}
	}
}
