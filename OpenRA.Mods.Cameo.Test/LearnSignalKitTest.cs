#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// LEARN_READINESS_02 step L1: the signal kit. The rules are pure and tested in every build; the counters and the set exist in the DEV build only (the release build keeps nothing).
	[TestFixture]
	public sealed class LearnSignalKitTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void BalanceIsSignedBoundedAndNullBelowTheEvidenceFloor()
		{
			Assert.That(LearnRule.Balance(8, 0, 4), Is.EqualTo(1.0));
			Assert.That(LearnRule.Balance(0, 8, 4), Is.EqualTo(-1.0));
			Assert.That(LearnRule.Balance(6, 2, 4), Is.EqualTo(0.5).Within(1e-12));
			Assert.That(LearnRule.Balance(3, 3, 4), Is.EqualTo(0.0));
			Assert.That(LearnRule.Balance(3, 0, 4), Is.Null, "three events are below the floor of four");
			Assert.That(LearnRule.Balance(0, 0, 0), Is.Null, "no events is no evidence, whatever the floor");
			Assert.That(LearnRule.Balance(1, 0, 0), Is.EqualTo(1.0), "a floor below 1 counts as 1");
			Assert.That(LearnRule.Balance(int.MaxValue, int.MaxValue, 1), Is.EqualTo(0.0), "no int overflow");
		}

		[Test]
		public void BalanceIsTheSameFormAsTheParityFloorSignal()
		{
			for (var up = 0; up < 6; up++)
				for (var down = 0; down < 6; down++)
					Assert.That(LearnRule.Balance(up, down, 1), Is.EqualTo(CrawlParityHold.FloorSignal(up, down)), up + "/" + down);
		}

		[Test]
		public void CountersSaturateAndIgnoreNonPositiveWeights()
		{
			Assert.That(LearnRule.Add(5, 0), Is.EqualTo(5));
			Assert.That(LearnRule.Add(5, -3), Is.EqualTo(5));
			Assert.That(LearnRule.Add(5, 2), Is.EqualTo(7));
			Assert.That(LearnRule.Add(0, int.MaxValue), Is.EqualTo(LearnRule.MaxWeight), "one note is cut at MaxWeight");
			var c = 0;
			for (var i = 0; i < 2000; i++)
				c = LearnRule.Add(c, LearnRule.MaxWeight);

			Assert.That(c, Is.EqualTo(LearnRule.CounterCap), "the counter saturates");
			Assert.That(LearnRule.Add(c, 1), Is.EqualTo(LearnRule.CounterCap));
		}

		[Test]
		public void ClampMakesNanAndInfinityNoEvidence()
		{
			Assert.That(LearnRule.Clamp((double?)double.NaN), Is.Null);
			Assert.That(LearnRule.Clamp((double?)double.PositiveInfinity), Is.Null);
			Assert.That(LearnRule.Clamp((double?)null), Is.Null);
			Assert.That(LearnRule.Clamp((double?)7.0), Is.EqualTo(1.0));
			Assert.That(LearnRule.Clamp((double?)-7.0), Is.EqualTo(-1.0));
			Assert.That(LearnRule.Clamp((double?)0.25), Is.EqualTo(0.25));
		}

		[Test]
		public void KnobIdsFollowTheFitterRule()
		{
			Assert.That(LearnRule.ValidKnob("power.target_factor"), Is.True);
			Assert.That(LearnRule.ValidKnob("crawl.pause_bound_ticks"), Is.True);
			Assert.That(LearnRule.ValidKnob(""), Is.False);
			Assert.That(LearnRule.ValidKnob(null), Is.False);
			Assert.That(LearnRule.ValidKnob("Power.Factor"), Is.False, "lower case only");
			Assert.That(LearnRule.ValidKnob("a__b"), Is.False, "no double underscore (the snapshot key is personality__knob)");
			Assert.That(LearnRule.ValidKnob("a b"), Is.False);
			Assert.That(LearnRule.ValidKnob(new string('a', 97)), Is.False);
		}

#if CAMEO_DEV_LOGGING
		static readonly LearnGameEnd End = new(30000, 1);

		static List<LearnSignal> Collected(LearnSignalSet set)
		{
			var into = new List<LearnSignal>();
			set.Collect(End, into);
			return into;
		}

		[Test]
		public void AnArmedKnobHandsOverItsBalanceAndAnUnarmedKnobNothing()
		{
			var on = true;
			var set = new LearnSignalSet();
			var power = set.Declare("power.target_factor", 4, () => on);
			var harv = set.Declare("harv.value_per_refinery", 4, () => false);
			power.Raise();
			power.Raise(3);
			power.Lower(2);
			harv.Raise(9);

			var signals = Collected(set);
			Assert.That(signals.Count, Is.EqualTo(1), "the unarmed knob hands over nothing");
			Assert.That(signals[0].Knob, Is.EqualTo("power.target_factor"));
			Assert.That(signals[0].Value, Is.EqualTo(1.0 / 3.0).Within(1e-12), "(4 - 2) / 6");

			on = false;
			Assert.That(Collected(set), Is.Empty, "the arm test is read at collect");
		}

		[Test]
		public void AnArmedKnobWithTooLittleEvidenceHandsOverNull()
		{
			var set = new LearnSignalSet();
			set.Declare("crawl.pause_bound_ticks", 5, () => true).Raise(2);
			var signals = Collected(set);
			Assert.That(signals.Count, Is.EqualTo(1));
			Assert.That(signals[0].Value, Is.Null, "armed, no evidence: the estimate is kept");
		}

		[Test]
		public void ACustomRuleIsClampedAndNanIsNull()
		{
			var set = new LearnSignalSet();
			set.DeclareRule("a.big", () => true, end => 9.0);
			set.DeclareRule("a.nan", () => true, end => double.NaN);
			set.DeclareRule("a.ticks", () => true, end => -end.Ticks / 1000.0);
			var s = Collected(set);
			Assert.That(s[0].Value, Is.EqualTo(1.0));
			Assert.That(s[1].Value, Is.Null);
			Assert.That(s[2].Value, Is.EqualTo(-1.0), "the rule reads the game end");
		}

		[Test]
		public void AThrowingRuleIsNoEvidenceAndNeverEscapes()
		{
			var set = new LearnSignalSet();
			set.DeclareRule("a.before", () => true, end => 0.5);
			set.DeclareRule("a.throws", () => true, end => throw new InvalidOperationException("rule fault"));
			set.Declare("a.armedthrows", 1, () => throw new InvalidOperationException("armed fault")).Raise();
			set.DeclareRule("a.after", () => true, end => -0.5);

			var s = Collected(set);
			Assert.That(set.RuleFaults, Is.EqualTo(2));
			Assert.That(s.Count, Is.EqualTo(4), "a fault does not drop the other knobs");
			Assert.That(s[0].Value, Is.EqualTo(0.5));
			Assert.That(s[1].Value, Is.Null, "a rule fault is no evidence");
			Assert.That(s[2].Value, Is.Null);
			Assert.That(s[3].Value, Is.EqualTo(-0.5));
		}

		[Test]
		public void TheSetIsBoundedAndRefusesBadDeclarationsWithoutCrashing()
		{
			var set = new LearnSignalSet();
			var first = set.Declare("a.one", 1, () => true);
			Assert.That(set.Declare("a.one", 9, () => false), Is.SameAs(first), "a knob id is declared once");
			Assert.That(set.Count, Is.EqualTo(1));

			set.Declare("Bad Name", 1, () => true).Raise();
			set.Declare("x__y", 1, () => true).Raise();
			set.DeclareRule("a.norule", () => true, null).Raise();
			Assert.That(set.Refused, Is.EqualTo(3));
			Assert.That(set.Count, Is.EqualTo(1), "a refused knob is not collected");

			for (var i = 0; i < 100; i++)
				set.Declare("k.n" + i, 1, () => true);

			Assert.That(set.Count, Is.EqualTo(LearnRule.MaxKnobsPerSet));
			Assert.That(Collected(set).Count, Is.EqualTo(LearnRule.MaxKnobsPerSet));
		}

		[Test]
		public void CountersAreBoundedAndTheOrderIsTheDeclarationOrder()
		{
			var set = new LearnSignalSet();
			var a = set.Declare("a.first", 1, () => true);
			set.Declare("b.second", 1, () => true);
			for (var i = 0; i < 5000; i++)
				a.Raise(LearnRule.MaxWeight);

			Assert.That(a.RaiseCount, Is.EqualTo(LearnRule.CounterCap));
			var s = Collected(set);
			Assert.That(s[0].Knob, Is.EqualTo("a.first"));
			Assert.That(s[1].Knob, Is.EqualTo("b.second"));
			Assert.That(s[0].Value, Is.EqualTo(1.0));
		}

		[Test]
		public void TwoSetsShareNoState()
		{
			var a = new LearnSignalSet();
			var b = new LearnSignalSet();
			a.Declare("k.x", 1, () => true).Raise(5);
			b.Declare("k.x", 1, () => true).Lower(5);
			Assert.That(Collected(a)[0].Value, Is.EqualTo(1.0));
			Assert.That(Collected(b)[0].Value, Is.EqualTo(-1.0), "per world and per seat: no static counter");
		}

		// MAPFEAT-N3-EVENTS-01: the exposure record's events are note COUNTS (one per note with a positive weight), not the weight sums the balance rule uses.
		[Test]
		public void EventsAreNoteCountsNotWeightSums()
		{
			var set = new LearnSignalSet();
			var k = set.Declare("a.cost", 1, () => true);
			k.Raise(400);
			k.Raise(250);
			k.Lower();
			k.Raise(0); // a zero weight is no note
			var s = Collected(set)[0];
			Assert.That(k.RaiseCount, Is.EqualTo(650), "the weights still drive the balance");
			Assert.That(s.Events, Is.EqualTo((2, 1)), "two raise notes and one lower note, whatever their weights");
		}

		[Test]
		public void ABalanceKnobThatNotedNothingReportsZeroEventsACustomRuleThatNotedNothingReportsNone()
		{
			var set = new LearnSignalSet();
			set.Declare("a.armed", 3, () => true);
			set.DeclareRule("a.rule", () => true, end => 0.25);
			var rule2 = set.DeclareRule("a.rule2", () => true, end => 0.25);
			rule2.Lower();
			var s = Collected(set);
			Assert.That(s[0].Events, Is.EqualTo((0, 0)), "it acted and saw nothing: information");
			Assert.That(s[1].Events, Is.Null, "its evidence is its own counters, not ours: no events claimed");
			Assert.That(s[2].Events, Is.EqualTo((0, 1)));
		}
#endif

		[Test]
		public void TheReleaseBuildKeepsNothing()
		{
			var kit = Source("mods/CA/Traits/BotModules/LearnSignalKit.cs");
			Assert.That(kit, Does.Not.Contain("static readonly"), "no static state");
			// No static FIELD of those types (a static method such as LearnRule.Add(int, int) holds no state).
			Assert.That(kit, Does.Not.Match(@"static\s+(int|long|Dictionary<[^>]*>|List<[^>]*>)\s+\w+\s*(=|;)"));
			Assert.That(kit, Does.Not.Contain("Random"), "no random draw");
			Assert.That(kit, Does.Contain("[Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tpublic void Raise(int weight = 1)"), "a note is compiled out of a release caller");
			Assert.That(kit, Does.Contain("[Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tpublic void Lower(int weight = 1)"));

			// The counters and the stored knobs sit inside the DEV block, so a release object holds no field.
			var counters = kit.IndexOf("\t\tint raise;", StringComparison.Ordinal);
			Assert.That(counters, Is.GreaterThan(kit.IndexOf("#if CAMEO_DEV_LOGGING", StringComparison.Ordinal)));
			Assert.That(kit.IndexOf("#else", counters, StringComparison.Ordinal), Is.GreaterThan(counters));
			Assert.That(kit, Does.Contain("readonly List<LearnKnob> knobs = new(4);"));
			Assert.That(kit.IndexOf("readonly List<LearnKnob> knobs", StringComparison.Ordinal), Is.GreaterThan(kit.IndexOf("public sealed class LearnSignalSet", StringComparison.Ordinal)));
			Assert.That(kit.Split(new[] { "#if CAMEO_DEV_LOGGING" }, StringSplitOptions.None).Length - 1, Is.EqualTo(kit.Split(new[] { "#endif" }, StringSplitOptions.None).Length - 1), "every DEV block is closed");

			Assert.That(kit, Does.Contain("into.Add(new LearnSignal(k.Name, value, k.Events));"), "MAPFEAT-N3-EVENTS-01: the kit hands its note counts over");

			var iface = Source("mods/CA/Traits/BotModules/IBotLearnSignals.cs");
			Assert.That(iface, Does.Contain("void CollectLearnSignals(in LearnGameEnd end, ICollection<LearnSignal> into);"), "the kit feeds the existing seam, which does not change");
		}
	}
}
