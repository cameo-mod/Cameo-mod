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
	// E4 ONE FIGHT QUOTE (design 02 section 2.8), slice E4-a: the pure maths only. Nothing reads it yet; the flag FightQuoteOne is E4-b.
	[TestFixture]
	public sealed class E4FightQuote01Test
	{
		// The enemy is the larger of the seen and merged threat, plus the remembered defence, plus the unlocated share at the learned permille.
		[Test]
		public void EnemyAtAddsTheRememberedDefenceAndTheUnlocatedShareOnTopOfTheThreat()
		{
			Assert.That(BotFightQuote.EnemyAt(seenNow: 800, mergedThreat: 500, rememberedDefence: 300, unlocated: 1000, unlocatedPermille: 500),
				Is.EqualTo(800 + 300 + 500), "seen 800 beats merged 500; the unlocated 1000 at 500 per mille adds 500");
			Assert.That(BotFightQuote.EnemyAt(seenNow: 200, mergedThreat: 900, rememberedDefence: 0, unlocated: 0, unlocatedPermille: 500),
				Is.EqualTo(900), "the merged threat wins when it is larger");
		}

		// Negative inputs count as 0; the permille is clamped to 0..1000.
		[Test]
		public void NegativeInputsCountAsZeroAndThePermilleIsClamped()
		{
			Assert.That(BotFightQuote.EnemyAt(-5, -7, -9, -11, 500), Is.EqualTo(0));
			Assert.That(BotFightQuote.EnemyAt(0, 0, 0, 1000, 5000), Is.EqualTo(1000), "a permille above 1000 is clamped to the plain share");
			Assert.That(BotFightQuote.EnemyAt(0, 0, 0, 1000, -3), Is.EqualTo(0), "a permille below 0 is clamped to none");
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
