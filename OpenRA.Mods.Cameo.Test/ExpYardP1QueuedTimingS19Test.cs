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
using OpenRA.Mods.CA.Traits;
using Part = OpenRA.Mods.CA.Traits.SiteDefenceValue.Part;
using Threat = OpenRA.Mods.CA.Traits.ExpYardP1RefineryCA.Threat;

namespace OpenRA.Mods.Cameo.Test
{
	// S19-R2 (Orchestrator S19 triage 39c3f57a; review Fable): a queued defence protects an expansion site only if its predicted finish (the wait behind the items
	// ahead of it in its queue plus its own build time) is before the enemy ETA. The accessor rates it operational / timely committed / planned; only the first two
	// count. A threat still never delays the refinery beyond the A2 hold (A1).
	[TestFixture]
	public sealed class ExpYardP1QueuedTimingS19Test
	{
		[Test]
		public void AQueuedDefenceCountsOnlyIfItFinishesBeforeTheEnemyArrives()
		{
			Assert.That(SiteDefenceValue.QueuedPart(299, 300, 750), Is.EqualTo(Part.TimelyCommitted));
			Assert.That(SiteDefenceValue.QueuedPart(300, 300, 750), Is.EqualTo(Part.Planned), "finishing as the enemy arrives is too late");
			Assert.That(SiteDefenceValue.QueuedPart(500, 300, 750), Is.EqualTo(Part.Planned), "before the refinery is not enough: the enemy ETA decides");
			Assert.That(SiteDefenceValue.QueuedPart(0, 0, 750), Is.EqualTo(Part.Planned), "an enemy already inside the radius: nothing queued is in time");
		}

		[Test]
		public void WithNoEnemyEtaTheRefineryCompletionIsTheDeadline()
		{
			Assert.That(SiteDefenceValue.QueuedPart(749, -1, 750), Is.EqualTo(Part.TimelyCommitted));
			Assert.That(SiteDefenceValue.QueuedPart(750, -1, 750), Is.EqualTo(Part.Planned));
		}

		[Test]
		public void OnlyOperationalAndTimelyCommittedCount()
		{
			Assert.That(SiteDefenceValue.Counts(Part.Operational), Is.True);
			Assert.That(SiteDefenceValue.Counts(Part.TimelyCommitted), Is.True);
			Assert.That(SiteDefenceValue.Counts(Part.Planned), Is.False);
		}

		[Test]
		public void TheEnemyEtaIsTheOneTheVerdictUses()
		{
			Assert.That(ExpYardP1RefineryCA.EnemyEta(new Threat(true, 0, 2000, true, 0, 400)), Is.Zero, "visible inside the radius = already here");
			Assert.That(ExpYardP1RefineryCA.EnemyEta(new Threat(true, 0, 0, false, 2000, 400)), Is.EqualTo(400));
			Assert.That(ExpYardP1RefineryCA.EnemyEta(new Threat(true, 0, 0, false, 0, -1)), Is.EqualTo(-1));
		}

		[Test]
		public void ADefenceBehindALongQueueHeadNoLongerProtectsTheSite()
		{
			// Queue: a 600-tick item ahead of a 200-tick turret; enemy predicted in 400 ticks. Pre-S19 the turret's own 200 ticks counted it; now it finishes at 800.
			var finish = 600L + 200L;
			Assert.That(SiteDefenceValue.Counts(SiteDefenceValue.QueuedPart(finish, 400, 750)), Is.False);
			var t = new Threat(true, 0, 0, false, 2000, 400);
			Assert.That(ExpYardP1RefineryCA.TrulyUnsafe(t, ExpYardP1RefineryCA.Friendly(0, 0, 0), 150, 750).Hold, Is.True, "the late turret is not friendly strength");
			Assert.That(ExpYardP1RefineryCA.TrulyUnsafe(t, ExpYardP1RefineryCA.Friendly(0, 0, 1400), 150, 750).Hold, Is.False, "a timely one would be");
		}
	}
}
