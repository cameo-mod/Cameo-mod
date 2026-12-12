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

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// ENG-FOG-COMPETENCE-01 D0b: the omniscient admission shadow. The comparison is pure; the source pins keep the gathering free of
	// escort planning, danger, routing, orders and random draws (design addendum 02, R1-R3).
	[TestFixture]
	public class EngineerAdmissionShadowTest
	{
		static string Engineer() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules/EngineerBotModule.cs")).Replace("\r\n", "\n");

		static ShadowCand C(uint id, long dist, int tier = 0, bool omni = true, bool admitted = true, bool unseen = false, bool record = true,
			bool ownerDiffers = false, bool dormant = false, bool full = false, bool claimed = false, bool escort = false) =>
			new(id, tier, dist, 1000, omni, admitted, unseen, record, ownerDiffers, dormant, full, claimed, escort);

		[Test]
		public void TheOrderingIsTierThenDistanceThenId()
		{
			var l = new List<ShadowCand> { C(5, 100, tier: 1), C(7, 300), C(6, 200), C(4, 200) };
			Assert.That(l[EngineerAdmissionShadow.First(l, false)].Id, Is.EqualTo(4u));
		}

		[Test]
		public void TheFoggedPickSkipsNonAdmittedAndClosedTargetsTheOmniscientPickDoesNot()
		{
			var l = new List<ShadowCand> { C(1, 10, admitted: false, unseen: true, record: false), C(2, 20), C(3, 30) };
			Assert.That(l[EngineerAdmissionShadow.First(l, false)].Id, Is.EqualTo(1u));
			Assert.That(l[EngineerAdmissionShadow.First(l, true)].Id, Is.EqualTo(2u));
		}

		[Test]
		public void AStaleOwnerAdmittedByTheFoggedReadIsNotInTheOmniscientList()
		{
			var l = new List<ShadowCand> { C(1, 10, omni: false), C(2, 20) };
			Assert.That(l[EngineerAdmissionShadow.First(l, false)].Id, Is.EqualTo(2u));
			Assert.That(l[EngineerAdmissionShadow.First(l, true)].Id, Is.EqualTo(1u));
		}

		[TestCase(false, false, true, false, ShadowWhy.NoFrozenRecord)]
		[TestCase(false, true, true, true, ShadowWhy.UnseenOwnerDiffers)]
		[TestCase(false, false, false, false, ShadowWhy.NotAdmitted)]
		public void ANonAdmittedPickNamesTheFogReason(bool admitted, bool record, bool unseen, bool ownerDiffers, ShadowWhy want)
		{
			var s = C(1, 10, admitted: admitted, unseen: unseen, record: record, ownerDiffers: ownerDiffers);
			Assert.That(EngineerAdmissionShadow.Explain(s, false), Is.EqualTo(want));
		}

		[Test]
		public void AnAdmittedPickIsExplainedByTheFirstClosingFlag()
		{
			Assert.That(EngineerAdmissionShadow.Explain(C(1, 10, dormant: true, full: true), false), Is.EqualTo(ShadowWhy.Dormant));
			Assert.That(EngineerAdmissionShadow.Explain(C(1, 10, full: true, claimed: true), false), Is.EqualTo(ShadowWhy.Full));
			Assert.That(EngineerAdmissionShadow.Explain(C(1, 10, claimed: true, escort: true), false), Is.EqualTo(ShadowWhy.Claimed));
			Assert.That(EngineerAdmissionShadow.Explain(C(1, 10, escort: true), false), Is.EqualTo(ShadowWhy.EscortBlocked));
			Assert.That(EngineerAdmissionShadow.Explain(C(1, 10), false), Is.EqualTo(ShadowWhy.RankedLower));
			Assert.That(EngineerAdmissionShadow.Explain(C(1, 10, dormant: true), true), Is.EqualTo(ShadowWhy.None), "the same pick is no difference");
		}

		[Test]
		public void TheTallyCountsSamplesDifferencesAndEmptyLists()
		{
			var t = new ShadowTally();
			t.Add(true, ShadowWhy.None);
			t.Add(true, ShadowWhy.NoFrozenRecord);
			t.Add(false, ShadowWhy.None);
			Assert.That(t.Samples, Is.EqualTo(3));
			Assert.That(t.Differing, Is.EqualTo(1));
			Assert.That(t.Empty, Is.EqualTo(1));
			Assert.That(t.Count(ShadowWhy.NoFrozenRecord), Is.EqualTo(1));
			Assert.That(t.Summary(), Does.StartWith("shadow_samples=3 shadow_differ=1 shadow_empty=1"));
		}

		[Test]
		public void TheGatheringIsPureAndInsideTheDevGuard()
		{
			var e = Engineer();
			var at = e.IndexOf("void ShadowCapturePick(", StringComparison.Ordinal);
			var end = e.IndexOf("void RecordCaptureResult(", at, StringComparison.Ordinal);
			var body = e.Substring(at, end - at);
			foreach (var banned in new[] { "BotRng", ".Random(", "QueueOrder", "QueueActivity", "ConsiderEscort(", "BlockedByEscort(", "Danger(", "SafeRoute(", "TryRoute(", "PathExists", "Judge(", "Stopwatch", "captureLedger." })
				Assert.That(body, Does.Not.Contain(banned), banned);

			Assert.That(body, Does.Contain("JudgeCore("), "the admission is read through the counter-free core");
			Assert.That(body, Does.Contain("ShadowActorCap"), "work is bounded in units");
			Assert.That(e.IndexOf("ShadowCapturePick(ShardTier, ClaimedByOutrankingAlly, baseCenter);", StringComparison.Ordinal), Is.GreaterThan(0));
			var call = e.IndexOf("ShadowCapturePick(ShardTier", StringComparison.Ordinal);
			Assert.That(e.LastIndexOf("#if CAMEO_DEV_LOGGING", call, StringComparison.Ordinal), Is.GreaterThan(e.LastIndexOf("#endif", call, StringComparison.Ordinal)), "the call is inside a DEV guard");
			Assert.That(call, Is.LessThan(e.IndexOf("CaptureRules.UsesPriorityPass(", StringComparison.Ordinal)), "before the priority-pass draw, so no draw order changes");
		}

		[Test]
		public void TheCountingJudgeWrapsTheCounterFreeCore()
		{
			var e = Engineer();
			var core = e.IndexOf("bool JudgeCore(", StringComparison.Ordinal);
			var coreEnd = e.IndexOf("FOG-REMEMBER-01 (Sol FIX): capture eligibility", core, StringComparison.Ordinal);
			Assert.That(e.Substring(core, coreEnd - core), Does.Not.Contain("captureLedger"));
		}
	}
}
