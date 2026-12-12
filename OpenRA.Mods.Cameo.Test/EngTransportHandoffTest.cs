#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// ENG-HANDOFF (BOT-WORLD-MODEL-01 step 3, design 05 section 4.6): a refused foot capture is offered to the transport provider. Pure memo rules, plus source
	// pins for the three refusal sites, the switch, the provider stamp and the one-call-per-tick cap (no World fixture exists for the engineer module).
	[TestFixture]
	public sealed class EngTransportHandoffTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string what) => text.Split(new[] { what }, StringSplitOptions.None).Length - 1;

		static string Code(string text) => string.Join("\n", text.Split('\n').Select(line =>
		{
			var i = line.IndexOf("//", StringComparison.Ordinal);
			return i >= 0 ? line[..i] : line;
		}));

		static string Section(string text, string from, string to)
		{
			var a = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), from);
			var b = text.IndexOf(to, a + from.Length, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), to);
			return text.Substring(a, b - a);
		}

		static string Engineer() => Code(Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs"));

		const int Base = 200;
		const int Max = 1600;

		static bool Refuse(Dictionary<ReachKey, ReachMemo> memos, ReachKey key, int tick, int generation = 1, int owner = 2, int availability = 3, bool unreachable = true) =>
			ReachMemoRules.Store(memos, key, ReachVerdict.HandoffRefused, unreachable, generation, owner, availability, tick, Base, Max);

		[Test]
		public void AHitNeedsAllThreeStampsAndATickBeforeTheRetryTick()
		{
			var memos = new Dictionary<ReachKey, ReachMemo>();
			var key = new ReachKey(7, 1);
			Assert.That(ReachMemoRules.Hit(memos, key, 1, 2, 3, 0), Is.False, "no entry");
			Refuse(memos, key, 100);

			Assert.That(ReachMemoRules.Hit(memos, key, 1, 2, 3, 101), Is.True);
			Assert.That(ReachMemoRules.Hit(memos, key, 1, 2, 3, 299), Is.True);
			Assert.That(ReachMemoRules.Hit(memos, key, 1, 2, 3, 300), Is.False, "the retry tick");
			Assert.That(ReachMemoRules.Hit(memos, key, 9, 2, 3, 101), Is.False, "topology generation");
			Assert.That(ReachMemoRules.Hit(memos, key, 1, 9, 3, 101), Is.False, "target owner");
			Assert.That(ReachMemoRules.Hit(memos, key, 1, 2, 9, 101), Is.False, "transport availability");
		}

		[Test]
		public void StampsMovedIsFalseWithoutAnEntryAndTrueOnEachStamp()
		{
			var memos = new Dictionary<ReachKey, ReachMemo>();
			var key = new ReachKey(7, 1);
			Assert.That(ReachMemoRules.StampsMoved(memos, key, 1, 2, 3), Is.False, "a site with no remembered answer is left to its wait");
			Refuse(memos, key, 100);
			Assert.That(ReachMemoRules.StampsMoved(memos, key, 1, 2, 3), Is.False);
			Assert.That(ReachMemoRules.StampsMoved(memos, key, 2, 2, 3), Is.True);
			Assert.That(ReachMemoRules.StampsMoved(memos, key, 1, 3, 3), Is.True);
			Assert.That(ReachMemoRules.StampsMoved(memos, key, 1, 2, 4), Is.True);
		}

		[Test]
		public void TheWaitDoublesPerRefusalUpToTheCapAndAnAcceptedRunResetsIt()
		{
			var memos = new Dictionary<ReachKey, ReachMemo>();
			var key = new ReachKey(7, 1);
			var waits = new List<int>();
			for (var i = 0; i < 6; i++)
			{
				Refuse(memos, key, 1000);
				waits.Add(memos[key].RetryTick - 1000);
			}

			Assert.That(waits, Is.EqualTo(new[] { 200, 400, 800, 1600, 1600, 1600 }));

			ReachMemoRules.Store(memos, key, ReachVerdict.HandoffQueued, true, 1, 2, 3, 5000, Base, Max);
			Assert.That(memos[key].Attempts, Is.Zero);
			Refuse(memos, key, 6000);
			Assert.That(memos[key].RetryTick, Is.EqualTo(6200), "the next refusal starts from the base wait");
		}

		[Test]
		public void StoreReportsAChangeOnlyWhenTheVerdictOrItsCauseChanges()
		{
			var memos = new Dictionary<ReachKey, ReachMemo>();
			var key = new ReachKey(7, 1);
			Assert.That(Refuse(memos, key, 100), Is.True, "first answer");
			Assert.That(Refuse(memos, key, 400), Is.False, "same answer again");
			Assert.That(Refuse(memos, key, 900, unreachable: false), Is.True, "the cause changed");
			Assert.That(ReachMemoRules.Store(memos, key, ReachVerdict.HandoffQueued, false, 1, 2, 3, 2000, Base, Max), Is.True);
		}

		[Test]
		public void TwoEngineersOnDifferentLandmassesKeepSeparateVerdicts()
		{
			var memos = new Dictionary<ReachKey, ReachMemo>();
			Refuse(memos, new ReachKey(7, 1), 100);
			Assert.That(ReachMemoRules.Hit(memos, new ReachKey(7, 1), 1, 2, 3, 150), Is.True);
			Assert.That(ReachMemoRules.Hit(memos, new ReachKey(7, 2), 1, 2, 3, 150), Is.False, "the other island's engineer is not held by this verdict");
			Assert.That(memos, Has.Count.EqualTo(1));
		}

		[Test]
		public void AnUnreachableCauseIsNeverStoredWithoutALandmass()
		{
			var memos = new Dictionary<ReachKey, ReachMemo>();
			var key = new ReachKey(7, 0);
			Refuse(memos, key, 100, unreachable: true);
			Assert.That(memos[key].Unreachable, Is.False);
			Assert.That(memos[key].Verdict, Is.EqualTo(ReachVerdict.HandoffRefused));
		}

		[Test]
		public void TheLandmassVerdictNeedsAReadyTopologyAKnownEngineerAndAKnownTarget()
		{
			Assert.That(ReachMemoRules.OnOtherLandmass(true, 1, new[] { 2, 3 }), Is.True);
			Assert.That(ReachMemoRules.OnOtherLandmass(true, 1, new[] { 2, 1 }), Is.False, "the target touches the engineer's landmass");
			Assert.That(ReachMemoRules.OnOtherLandmass(false, 1, new[] { 2 }), Is.False, "topology not ready");
			Assert.That(ReachMemoRules.OnOtherLandmass(true, 0, new[] { 2 }), Is.False, "engineer landmass unknown");
			Assert.That(ReachMemoRules.OnOtherLandmass(true, 1, Array.Empty<int>()), Is.False, "no landmass known around the target");
			Assert.That(ReachMemoRules.OnOtherLandmass(true, 1, new[] { 0, 0 }), Is.False);
			Assert.That(ReachMemoRules.OnOtherLandmass(true, 1, null), Is.False);
		}

		[Test]
		public void OneProviderCallPerTick()
		{
			var last = -1;
			Assert.That(ReachMemoRules.TakeCallSlot(ref last, 50), Is.True);
			Assert.That(ReachMemoRules.TakeCallSlot(ref last, 50), Is.False, "a second candidate in the same tick");
			Assert.That(ReachMemoRules.TakeCallSlot(ref last, 51), Is.True);
		}

		[Test]
		public void DeadTargetsLeaveTheMemo()
		{
			var memos = new Dictionary<ReachKey, ReachMemo>();
			Refuse(memos, new ReachKey(7, 1), 100);
			Refuse(memos, new ReachKey(7, 2), 100);
			Refuse(memos, new ReachKey(8, 1), 100);
			Assert.That(ReachMemoRules.DropDead(memos, id => id != 7), Is.EqualTo(2));
			Assert.That(memos.Keys, Is.EqualTo(new[] { new ReachKey(8, 1) }));
		}

		// The USER evidence (one derrick skipped 17,297 times): one unreachable target, a provider whose stamps never move, 1,000 passes 25 ticks apart.
		[Test]
		public void AThousandPassesOverOneUnreachableTargetMakeAHandfulOfCalls()
		{
			var memos = new Dictionary<ReachKey, ReachMemo>();
			var key = new ReachKey(7, 1);
			var calls = 0;
			var rows = 0;
			for (var pass = 0; pass < 1000; pass++)
			{
				var tick = pass * 25;
				if (ReachMemoRules.Hit(memos, key, 1, 2, 3, tick))
					continue;

				calls++;
				if (Refuse(memos, key, tick))
					rows++;
			}

			// 25,000 ticks: waits 200, 400, 800, then 1600 each.
			Assert.That(calls, Is.LessThanOrEqualTo(20));
			Assert.That(calls, Is.GreaterThanOrEqualTo(10), "the memo never freezes the site: it is asked again at the cap wait");
			Assert.That(rows, Is.EqualTo(1), "one row per verdict change");
		}

		[Test]
		public void ATechSiteIsOfferedOnlyWhenItsPlanWantsAnEngineer()
		{
			Assert.That(TechContestRules.WantsEngineer(TechContestRules.TechSiteState.Neutral), Is.True);
			Assert.That(TechContestRules.WantsEngineer(TechContestRules.TechSiteState.EnemyHeld), Is.True);
			foreach (var state in Enum.GetValues<TechContestRules.TechSiteState>())
				if (state != TechContestRules.TechSiteState.Neutral && !TechContestRules.PlanEnemyHeld(state, true).SendEngineer)
					Assert.That(TechContestRules.WantsEngineer(state), Is.False, state.ToString());
		}

		[Test]
		public void TheSwitchIsOffInCodeAndArmedInTheYaml()
		{
			Assert.That(Engineer(), Does.Contain("public readonly bool TransportHandoff = false;"));
			Assert.That(Engineer(), Does.Contain("bool HandoffOn => Info.TransportHandoff;"));
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\n\t\tTransportHandoff: true\n"));
		}

		[Test]
		public void EachRefusalSiteOffersTheHandoffBeforeItsSkip()
		{
			var code = Engineer();

			// Tech contest (F4): only when unreachable and the plan wants an engineer; the skip row follows.
			var tech = Section(code, "if (!sendEngineer)", "RecordCapture(world.WorldTick, \"tech_contest\", \"skipped\", reachable ? \"no_send\" : \"unreachable\", site);");
			Assert.That(tech, Does.Contain("if (!reachable && TechContestRules.WantsEngineer(state) && TryHandoff(bot, leases, engineer.Actor, site, \"tech_contest\"))"));

			// Tech contest: the route-retry guard and the Note calls (Sonnet N2) are under the switch, so off = the old pass.
			Assert.That(code, Does.Contain("if (HandoffOn && RouteRetryHeld(site, ref techRetries))"));
			Assert.That(code, Does.Contain("if (HandoffOn)\n\t\t\t\t\t{\n\t\t\t\t\t\tif (reachable)\n\t\t\t\t\t\t\tNoteRouteAccepted(site);\n\t\t\t\t\t\telse\n\t\t\t\t\t\t\tNoteRouteRefused(site);"));

			Assert.That(code, Does.Contain("NoteRouteRefused(target);\n\t\t\t\t\t\tif (TryHandoff(bot, leases, capturer.Actor, target, \"random\"))\n\t\t\t\t\t\t\tbreak;\n\n\t\t\t\t\t\tRecordCapture(world.WorldTick, \"random\", \"refused\", \"route_refused\", target);"));
			Assert.That(code, Does.Contain("NoteRouteRefused(target);\n\t\t\t\t\tif (TryHandoff(bot, leases, capturer.Actor, target, \"priority\"))"));
			Assert.That(Count(code, "TryHandoff(bot, leases,"), Is.EqualTo(3));
			Assert.That(Count(code, "TryHandoffWhileHeld(bot, leases,"), Is.EqualTo(3));
		}

		[Test]
		public void TheHandoffIsGatedCappedAndGoesThroughTheOneTransportRunPath()
		{
			var core = Section(Engineer(), "bool HandoffCore(", "\n\t\t}\n");
			Assert.That(core, Does.StartWith("bool HandoffCore(IBot bot, IBotUnitLeases leases, Actor engineer, Actor target, string pass, bool heldOnly)\n\t\t{\n\t\t\tif (!HandoffOn)\n\t\t\t\treturn false;\n\n\t\t\tif (TransportProvider() is not { } provider)"));

			// F5: a target the in-line roll already offered in this tick is not offered again.
			Assert.That(core, Does.Contain("if (rolledForTransportTick == tick && rolledForTransport.Contains(target.ActorID))\n\t\t\t\treturn false;"));
			Assert.That(Engineer(), Does.Contain("NoteRolledForTransport(target);"));

			// Order: memo first (no call, no slot used), then the one-call slot, then the provider.
			var hit = core.IndexOf("ReachMemoRules.Hit(", StringComparison.Ordinal);
			var slot = core.IndexOf("ReachMemoRules.TakeCallSlot(ref handoffCallTick, tick)", StringComparison.Ordinal);
			var run = core.IndexOf("TryTransportRun(bot, leases, [engineer], target, [target], provider, true, constraints)", StringComparison.Ordinal);
			var store = core.IndexOf("ReachMemoRules.Store(", StringComparison.Ordinal);
			Assert.That(hit, Is.GreaterThan(0));
			Assert.That(slot, Is.GreaterThan(hit));
			Assert.That(run, Is.GreaterThan(slot));
			Assert.That(store, Is.GreaterThan(run));

			// Sonnet N3: no constraints = refused here, the provider is not asked.
			Assert.That(core, Does.Contain("var used = constraints == null ? 0 : TryTransportRun("));

			// No random draw on any hand-off path, and the foot route test is never inside it (the memo cannot suppress TryRoute).
			Assert.That(core, Does.Not.Contain("BotRng"));
			Assert.That(core, Does.Not.Contain("TryRoute("));
		}

		[Test]
		public void TheTopologyAndTheProviderAreResolvedAtUse()
		{
			var code = Engineer();
			Assert.That(code, Does.Contain("IBotTransportTopology HandoffTopology() =>\n\t\t\tworld.WorldActor.TraitsImplementing<IBotTransportTopology>().FirstOrDefault(t => t.Ready);"));
			Assert.That(code, Does.Not.Match(@"\n\t\t(readonly )?IBotTransportTopology \w+;"), "no topology field");
			Assert.That(code, Does.Not.Match(@"\n\t\t(readonly )?IBotCaptureTransportProvider \w+;"), "no provider field");
		}

		[Test]
		public void EveryProviderOverridesTheAvailabilityStamp()
		{
			Assert.That(Code(Source("mods/CA/Traits/BotModules/IBotCaptureTransportProvider.cs")), Does.Contain("int TransportAvailabilityVersion => 0;"));

			// Every non-test implementer in the solution. Today: the transport commander only.
			var root = Path.Combine(AppContext.BaseDirectory, "source", "mods");
			var implementers = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories)
				.Select(f => Code(File.ReadAllText(f).Replace("\r\n", "\n")))
				.Where(text => System.Text.RegularExpressions.Regex.IsMatch(text, @"class \w+[^{;]*\bIBotCaptureTransportProvider\b[^{;]*\{"))
				.ToList();
			Assert.That(implementers, Is.Not.Empty);
			foreach (var text in implementers)
				Assert.That(text, Does.Contain("int IBotCaptureTransportProvider.TransportAvailabilityVersion"));

			var frans = Code(Source("mods/Fransbot/Traits/FransTransportCommanderBotModule.cs"));
			var stamp = Section(frans, "int IBotCaptureTransportProvider.TransportAvailabilityVersion", "\n\t\t}\n");
			Assert.That(stamp, Does.Contain("var signature = (missions.Count, transportReservations.Count, carriers);"));
			Assert.That(stamp, Does.Contain("if (availabilityTick == world.WorldTick)\n\t\t\t\t\treturn availabilityVersion;"), "one walk per world tick");
			Assert.That(stamp, Does.Not.Contain("Order"));
		}
	}
}
