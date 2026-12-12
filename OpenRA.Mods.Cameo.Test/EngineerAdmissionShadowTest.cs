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
			Assert.That(l[EngineerAdmissionShadow.First(l)].Id, Is.EqualTo(4u));
		}

		[Test]
		public void TheOmniscientPickIgnoresCandidatesTheOmniscientListDoesNotHold()
		{
			var l = new List<ShadowCand> { C(1, 10, omni: false), C(2, 20), C(3, 5, admitted: false, unseen: true, record: false) };
			Assert.That(l[EngineerAdmissionShadow.First(l)].Id, Is.EqualTo(3u), "an unadmitted but live target is the omniscient first");
			Assert.That(EngineerAdmissionShadow.First(new List<ShadowCand> { C(1, 10, omni: false) }), Is.EqualTo(-1));
		}

		[Test]
		public void TheWorkBoundCountsEnumeratedItemsNotMatches()
		{
			var into = new List<int>();
			EngineerAdmissionShadow.Gather(System.Linq.Enumerable.Range(0, 10000), 100, i => i == 9999, into, out var truncated);
			Assert.That(truncated, Is.True, "a non-matching prefix longer than the cap truncates the search");
			Assert.That(into, Is.Empty);

			into.Clear();
			EngineerAdmissionShadow.Gather(System.Linq.Enumerable.Range(0, 100), 100, i => i % 50 == 0, into, out truncated);
			Assert.That(truncated, Is.False);
			Assert.That(into, Is.EqualTo(new[] { 0, 50 }));
		}

		[TestCase(true, true, 500, false, false, true)]   // absent plan
		[TestCase(true, true, 500, false, true, true)]    // wrong target's plan (never matches)
		[TestCase(true, true, 500, true, false, true)]    // matching but unready
		[TestCase(true, true, 500, true, true, false)]    // matching and ready: the real pass takes it
		[TestCase(true, true, 0, false, false, false)]    // undefended
		[TestCase(true, false, 500, false, false, false)] // not escort-eligible (enemy-base stealth)
		[TestCase(false, true, 500, false, false, false)] // escorts off
		public void TheEscortSnapshotMatchesTheRealDecision(bool on, bool eligible, int defence, bool matches, bool ready, bool held)
		{
			Assert.That(EngineerAdmissionShadow.EscortHeld(on, eligible, defence, matches, ready), Is.EqualTo(held));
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
		public void TheTallyCountsSamplesDifferencesEmptyFogOnlyAndTruncated()
		{
			var t = new ShadowTally();
			t.Add(true, true, ShadowWhy.None);
			t.Add(true, true, ShadowWhy.NoFrozenRecord);
			t.Add(false, false, ShadowWhy.None);
			t.Add(false, true, ShadowWhy.None);
			t.AddTruncated();
			Assert.That(t.Samples, Is.EqualTo(5));
			Assert.That(t.Differing, Is.EqualTo(2), "a fog-only pick is a difference");
			Assert.That(t.Empty, Is.EqualTo(1), "both empty is not");
			Assert.That(t.Truncated, Is.EqualTo(1));
			Assert.That(t.Count(ShadowWhy.FogOnly), Is.EqualTo(1));
			Assert.That(t.Summary("p"), Does.StartWith("p_samples=5 p_differ=2 p_empty=1 p_truncated=1"));
		}

		[Test]
		public void TheShadowRunsInsideTheRealPassesAfterTheirChoiceAndTouchesNoLiveState()
		{
			var e = Engineer();
			var at = e.IndexOf("void ShadowPick(", StringComparison.Ordinal);
			var end = e.IndexOf("void RecordCaptureResult(", at, StringComparison.Ordinal);
			var body = e.Substring(at, end - at);
			foreach (var banned in new[] { "BotRng", ".Random(", "QueueOrder", "QueueActivity", "ConsiderEscort(", "BlockedByEscort(", "Danger(", "SafeRoute(", "TryRoute(", "PathExists", "Judge(", "Stopwatch", "captureLedger.", "escort =", "escort.DefenceValue =", "dormantUntil", "assigned[", "next =", "Func<" })
				Assert.That(body, Does.Not.Contain(banned), banned);

			Assert.That(body, Does.Contain("JudgeCore("), "the admission is read through the counter-free core");
			Assert.That(body, Does.Contain("ShadowActorCap"), "work is bounded in units");
			Assert.That(body, Does.Contain("EngineerAdmissionShadow.Gather("), "the bound counts enumerated items");

			// Hook sites: inside a DEV guard, after the real choice, nothing else in the guard.
			var priority = "#if CAMEO_DEV_LOGGING\n				if (ShadowDue(0))\n					ShadowPick(0, shardRank, shardSize, claimsAhead, baseCenter, null, ordered.Count > 0 ? ordered[0] : null);\n#endif\n";
			var random = "#if CAMEO_DEV_LOGGING\n			if (ShadowDue(1))\n				ShadowPick(1, shardRank, shardSize, claimsAhead, default, randPlayer,\n					targets.FirstOrDefault(t => !TargetFull(t) && !Dormant(t) && !ShadowEscortHeld(t)));\n#endif\n";
			Assert.That(Count(e, priority), Is.EqualTo(1));
			Assert.That(Count(e, random), Is.EqualTo(1));
			Assert.That(e.IndexOf(priority, StringComparison.Ordinal), Is.GreaterThan(e.IndexOf("var ordered = candidates.Where(t => !BlockedByEscort(t)).ToList();", StringComparison.Ordinal)));
			Assert.That(e.IndexOf(random, StringComparison.Ordinal), Is.GreaterThan(e.IndexOf("var randPlayer = randPlayers.Random(", StringComparison.Ordinal)), "after the real draw");
			Assert.That(e.IndexOf(random, StringComparison.Ordinal), Is.GreaterThan(e.IndexOf("var targets = capturable.Where(t => !ClaimedByOutrankingAlly(t)).ToList();", StringComparison.Ordinal)));
			Assert.That(e, Does.Not.Contain("ShadowCapturePick"), "the pre-draw hook is gone");
			var shadowEscort = e.Substring(e.IndexOf("bool ShadowEscortHeld(", StringComparison.Ordinal), 600);
			Assert.That(shadowEscort, Does.Not.Contain("ConsiderEscort(").And.Not.Contain("DefenceValue ="), "a read-only snapshot of the escort decision");
		}

		static int Count(string text, string needle)
		{
			var n = 0;
			for (var i = 0; (i = text.IndexOf(needle, i, StringComparison.Ordinal)) >= 0; i += needle.Length)
				n++;

			return n;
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
