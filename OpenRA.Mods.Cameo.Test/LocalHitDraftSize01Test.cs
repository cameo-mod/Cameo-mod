// SPDX-License-Identifier: GPL-3.0-or-later
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class LocalHitDraftSize01Test
	{
		[TestCase(0, 150, 3)]
		[TestCase(500, 150, 2)]
		[TestCase(1000, 150, 0)]
		[TestCase(1500, 150, 0)]
		[TestCase(0, 1, 2)]
		[TestCase(750, 999, 2)]
		public void DraftOnlyTheUncoveredValue(int covered, int margin, int expected)
		{
			var pool = new[] { 500, 500, 500, 500, 500 };
			Assert.That(LocalHitDraftCA.Count(pool, 1000, covered, margin), Is.EqualTo(expected));
		}

		[Test]
		public void OnlyRealAttackersRefreshAnExistingGuardWithoutADraft()
		{
			Assert.That(LocalHitDraftCA.Refresh(0, false, true), Is.False);
			Assert.That(LocalHitDraftCA.Refresh(0, true, true), Is.True);
			Assert.That(LocalHitDraftCA.Refresh(1, false, false), Is.True);
		}

		[Test]
		public void AlternatingAssetsRememberHitsAndShareOneCooldown()
		{
			var hits = new LocalHitDraftCA.RepeatHits();
			Assert.That(hits.TopUp(3, 10, 10, 9, 3), Is.Zero);
			Assert.That(hits.TopUp(4, 10, 10, 9, 3), Is.Zero);
			Assert.That(hits.TopUp(3, 20, 10, 9, 3), Is.EqualTo(3));
			Assert.That(hits.TopUp(4, 20, 10, 9, 3), Is.Zero);
			Assert.That(hits.TopUp(4, 29, 10, 9, 3), Is.Zero);
			Assert.That(hits.TopUp(4, 30, 10, 1, 3), Is.EqualTo(1));
			Assert.That(hits.TopUp(3, 41, 10, 9, 3), Is.Zero);
		}

		[Test]
		public void HiddenHitCannotStackDrafts()
		{
			Assert.That(LocalHitDraftCA.Blind(11, 3, false), Is.EqualTo(3));
			Assert.That(LocalHitDraftCA.Blind(11, 3, true), Is.Zero);
			Assert.That(LocalHitDraftCA.Blind(1, 3, false), Is.EqualTo(1));
		}
	}
}
