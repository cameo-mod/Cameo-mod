#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;
using Inputs = OpenRA.Mods.Cameo.Traits.BotModules.CrawlAdmissionRule.Inputs;
using Peak = OpenRA.Mods.Cameo.Traits.BotModules.CrawlAdmissionRule.Peak;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL_FULL_COMMIT_DESIGN_02 slice S3 part a: the pure rules of D5. The cases are the NW 1v1 of design section 1.3.
	[TestFixture]
	public sealed class CrawlAdmissionRuleTest
	{
		//                         threat guard pct coverAim min yield ratio floor
		static Inputs Calm() => new(0, 0, 100, 0, 600, false, 300, 120);

		[Test]
		public void ACalmCorridorAdmits()
		{
			Assert.That(CrawlAdmissionRule.Verdict(Calm()), Is.EqualTo("admit"));
			Assert.That(CrawlAdmissionRule.PickAdmits(Calm()), Is.True);
		}

		// NW tick 8250: guard 3790 against threat 7360 was the first refusal, and only because the threat had reached the frontier. On the route it stood earlier.
		[Test]
		public void ThreatAnywhereOnTheRouteContestsUnlessTheGuardOutweighsIt()
		{
			Assert.That(CrawlAdmissionRule.Verdict(new Inputs(7360, 3790, 100, 0, 600, false, 300, 120)), Is.EqualTo("corridor"));
			Assert.That(CrawlAdmissionRule.Verdict(new Inputs(7360, 7360, 100, 0, 600, false, 300, 120)), Is.EqualTo("admit"), "a guard that outweighs the threat still crawls");
			Assert.That(CrawlAdmissionRule.Verdict(new Inputs(7360, 3790, 50, 0, 600, false, 300, 120)), Is.EqualTo("admit"), "the learned percent");
		}

		// NW ticks 6250-7250: the frontier sat inside the cover of the crawl's own towers and the parity floor was lifted. The aim was not covered.
		[Test]
		public void CoverCountsAtTheAimNotAtTheFrontier()
		{
			var uncoveredAim = new Inputs(0, 0, 100, 0, 600, false, 80, 120);
			Assert.That(CrawlAdmissionRule.Verdict(uncoveredAim), Is.EqualTo("parity"), "the crawl no longer licenses itself");

			var coveredAim = new Inputs(0, 0, 100, 600, 600, false, 80, 120);
			Assert.That(CrawlAdmissionRule.Verdict(coveredAim), Is.EqualTo("admit"), "a link that lands inside existing cover is exempt (R-b intent kept)");
			Assert.That(CrawlAdmissionRule.Verdict(new Inputs(7360, 0, 100, 600, 600, false, 80, 120)), Is.EqualTo("admit"), "cover at the aim lifts the corridor test too");
			Assert.That(CrawlAdmissionRule.CoveredAtAim(new Inputs(0, 0, 100, 9999, 0, false, 80, 120)), Is.False, "cover min 0 = cover is not used");
		}

		[Test]
		public void AYieldingGoalIsContestedEvenUnderCover()
		{
			Assert.That(CrawlAdmissionRule.Verdict(new Inputs(0, 0, 100, 600, 600, true, 300, 120)), Is.EqualTo("presence"));
		}

		[Test]
		public void TheFirstFailingInputIsNamed()
		{
			Assert.That(CrawlAdmissionRule.Verdict(new Inputs(7360, 0, 100, 0, 600, true, 80, 120)), Is.EqualTo("corridor"));
			Assert.That(CrawlAdmissionRule.Verdict(new Inputs(0, 0, 100, 0, 600, true, 80, 120)), Is.EqualTo("presence"));
			Assert.That(CrawlAdmissionRule.Verdict(new Inputs(0, 0, 100, 0, 600, false, 80, 0)), Is.EqualTo("admit"), "a parity floor of 0 never blocks");
		}

		// NW: the remembered enemy army fell from 4840 (tick 7500 scale) to 1460 while the enemy grew. The peak holds for the learned time.
		[Test]
		public void TheEnemyPeakHoldsForTheLearnedTimeAndNoLonger()
		{
			var peak = CrawlAdmissionRule.NotePeak(default, 4840, 6000, 1500);
			Assert.That(peak.Value, Is.EqualTo(4840));

			peak = CrawlAdmissionRule.NotePeak(peak, 1460, 7000, 1500);
			Assert.That(peak.Value, Is.EqualTo(4840), "a fading memory does not lower the reading inside the hold");
			Assert.That(CrawlAdmissionRule.EnemyStrength(peak, 1460), Is.EqualTo(4840));

			peak = CrawlAdmissionRule.NotePeak(peak, 1460, 7500, 1500);
			Assert.That(peak.Value, Is.EqualTo(4840), "exactly the hold: still held");

			peak = CrawlAdmissionRule.NotePeak(peak, 1460, 7501, 1500);
			Assert.That(peak.Value, Is.EqualTo(1460), "past the hold the reading takes over: no eternal ghost army");
			Assert.That(peak.Tick, Is.EqualTo(7501));

			peak = CrawlAdmissionRule.NotePeak(peak, 9000, 7600, 1500);
			Assert.That(peak.Value, Is.EqualTo(9000), "a higher reading replaces the peak at once");

			Assert.That(CrawlAdmissionRule.EnemyStrength(default, 700), Is.EqualTo(700), "nothing held yet");
			Assert.That(CrawlAdmissionRule.EnemyStrength(default, -5), Is.EqualTo(0));
			Assert.That(CrawlAdmissionRule.NotePeak(default, -5, 10, 1500).Value, Is.EqualTo(0));
		}

		[Test]
		public void TheKnobsAreClampedToTheirBounds()
		{
			Assert.That(CrawlAdmissionRule.ClampPeakHoldTicks(1), Is.EqualTo(500));
			Assert.That(CrawlAdmissionRule.ClampPeakHoldTicks(999999), Is.EqualTo(4000));
			Assert.That(CrawlAdmissionRule.ClampPeakHoldTicks(CrawlAdmissionRule.PeakHoldPriorTicks), Is.EqualTo(1500));
			Assert.That(CrawlAdmissionRule.ClampSampleNodes(0), Is.EqualTo(4));
			Assert.That(CrawlAdmissionRule.ClampSampleNodes(99), Is.EqualTo(16));
			Assert.That(CrawlAdmissionRule.ClampSampleNodes(CrawlAdmissionRule.SampleNodesPrior), Is.EqualTo(8));

			// A wild learned hold cannot keep a peak for ever: the clamp applies inside NotePeak.
			var peak = CrawlAdmissionRule.NotePeak(default, 5000, 0, 999999);
			Assert.That(CrawlAdmissionRule.NotePeak(peak, 10, 4001, 999999).Value, Is.EqualTo(10));
			Assert.That(CrawlAdmissionRule.NotePeak(new Peak(5000, int.MinValue), 10, int.MaxValue, 1500).Value, Is.EqualTo(10), "no overflow at the edges of the tick range");
		}

		[Test]
		public void TheCachedVerdictEndsWithANewSightingAGoalOrAnAimChange()
		{
			var aim = new CPos(60, 61);
			Assert.That(CrawlAdmissionRule.CacheValid(7, aim, 42, 7, aim, 42), Is.True);
			Assert.That(CrawlAdmissionRule.CacheValid(7, aim, 42, 7, aim, 43), Is.False, "a new threat sighting");
			Assert.That(CrawlAdmissionRule.CacheValid(7, aim, 42, 8, aim, 42), Is.False);
			Assert.That(CrawlAdmissionRule.CacheValid(7, aim, 42, 7, new CPos(61, 61), 42), Is.False);
		}

		// NW: two links per admission. One admission buys one link.
		[Test]
		public void OneAdmissionBuysOneLink()
		{
			Assert.That(CrawlAdmissionRule.AdmissionOpen(5, -1), Is.True);
			Assert.That(CrawlAdmissionRule.AdmissionOpen(5, 4), Is.True);
			Assert.That(CrawlAdmissionRule.AdmissionOpen(5, 5), Is.False, "this admission already paid for its link");
			Assert.That(CrawlAdmissionRule.AdmissionOpen(-1, -1), Is.False, "no admission, no link");
		}
	}
}
