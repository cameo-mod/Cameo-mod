#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// ENGINEER-CAPTURE-02 (USER ruling 12-06): the engineer's SafeRoute searches per world tick are a LEARNED count under a HARD perf cap.
	// World-free: the real EngineerRouteCap clamp runs here against a stub knob provider; the wiring in SafeRoute is tied to it by source pins.
	[TestFixture]
	public sealed class EngCapture02Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Engineer() => Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");

		sealed class Knobs : IBotLearnedKnobs
		{
			readonly int value;
			readonly bool has;
			public string Asked;
			public Knobs(int value, bool has = true) { this.value = value; this.has = has; }
			public bool TryResolvePermille(string knob, out int permille) { Asked = knob; permille = value; return has; }
		}

		// ---- the clamp: 1 .. hard cap, never past it ----

		[Test]
		public void WithoutAProviderOrAKnobTheCountIsThePrior()
		{
			Assert.That(EngineerRouteCap.Effective(null, 3, 4), Is.EqualTo(3), "no provider");
			Assert.That(EngineerRouteCap.Effective(new Knobs(2000, has: false), 3, 4), Is.EqualTo(3), "a knob the snapshot does not hold");
			Assert.That(EngineerRouteCap.Effective(new Knobs(1000), 3, 4), Is.EqualTo(3), "a neutral learned value");
		}

		[Test]
		public void ALearnedValueNeverPassesTheHardCapOrDropsBelowOne()
		{
			Assert.That(EngineerRouteCap.Effective(new Knobs(int.MaxValue), 3, 4), Is.EqualTo(4), "huge estimate stops at the hard cap");
			Assert.That(EngineerRouteCap.Effective(new Knobs(1500), 3, 4), Is.EqualTo(4), "4.5 rounds to 5 and stops at 4");
			Assert.That(EngineerRouteCap.Effective(new Knobs(0), 3, 4), Is.EqualTo(1), "a zero estimate never turns the cap off");
			Assert.That(EngineerRouteCap.Effective(new Knobs(200), 3, 4), Is.EqualTo(1));
			Assert.That(EngineerRouteCap.Effective(new Knobs(1340), 3, 4), Is.EqualTo(4), "4.02 rounds to 4");
			Assert.That(EngineerRouteCap.Effective(new Knobs(700), 3, 4), Is.EqualTo(2), "2.1 rounds to 2");
		}

		[Test]
		public void AHardCapBelowOneLeavesThePriorAsTheOnlyBound()
		{
			Assert.That(EngineerRouteCap.Effective(new Knobs(int.MaxValue), 3, 0), Is.EqualTo(3));
			Assert.That(EngineerRouteCap.Effective(new Knobs(int.MaxValue), 3, -1), Is.EqualTo(3));
			Assert.That(EngineerRouteCap.Effective(null, 3, 0), Is.EqualTo(3));
		}

		[Test]
		public void APriorAboveTheHardCapIsHeldAtTheHardCapWithOrWithoutAProvider()
		{
			Assert.That(EngineerRouteCap.Effective(null, 6, 4), Is.EqualTo(4), "the hard cap wins over the yaml prior");
			Assert.That(EngineerRouteCap.Effective(new Knobs(1000), 6, 4), Is.EqualTo(4));
		}

		[Test]
		public void AnUnlimitedPriorIsNeverLearned()
		{
			// SafeRouteCallsPerTick 0 = unlimited (ENG-ROUTE-01): the cap is off and there is nothing to learn.
			var knobs = new Knobs(50);
			Assert.That(EngineerRouteCap.Effective(knobs, 0, 4), Is.EqualTo(0));
			Assert.That(knobs.Asked, Is.Null, "the provider is not even asked");
		}

		[Test]
		public void TheKnobNameIsTheRegisteredOne()
		{
			Assert.That(EngineerRouteCap.Knob, Is.EqualTo("engineer.route_calls"));
			var knobs = new Knobs(1000);
			EngineerRouteCap.Effective(knobs, 3, 4);
			Assert.That(knobs.Asked, Is.EqualTo("engineer.route_calls"));
		}

		// ---- wiring: off in code, armed in yaml, resolved once per refresh, ablatable ----

		[Test]
		public void TheSwitchIsOffInCodeAndArmedInTheGenericBotYamlWithTheHardCapPinned()
		{
			var e = Engineer();
			Assert.That(e, Does.Contain("public readonly bool LearnedRouteCalls = false;"));
			Assert.That(e, Does.Contain("public readonly int SafeRouteCallsHardCap = 3;"), "the code default never passes the ENG-ROUTE-01 cap");

			var player = MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes;
			var engineer = player.Single(n => n.Key == "EngineerBotModule").Value.Nodes;
			Assert.That(engineer.Single(n => n.Key == "LearnedRouteCalls").Value.Value, Is.EqualTo("true"));
			Assert.That(int.Parse(engineer.Single(n => n.Key == "SafeRouteCallsHardCap").Value.Value), Is.EqualTo(4));
			Assert.That(int.Parse(engineer.Single(n => n.Key == "SafeRouteCallsPerTick").Value.Value), Is.InRange(1, 4), "the prior sits inside the hard cap");
		}

		[Test]
		public void TheRegistryRowMatchesTheCodeBoundsAndKnobName()
		{
			// The row = the key line plus its 8-space-indented fields, up to the next 4-space key.
			var match = Regex.Match(Source("packaging/learnables.yaml"), @"\n    engineer\.route_calls:\n((?:        [^\n]*\n)+)");
			Assert.That(match.Success, Is.True, "the knob is registered");
			var row = match.Groups[1].Value;

			Assert.That(row, Does.Contain("bounds: min=1,max=4,safety_floor=1,unit=calls_per_tick"), "min = the floor, max = the yaml hard cap");
			Assert.That(row, Does.Contain("prior: 3\n"));
			Assert.That(row, Does.Contain("state: wired_inert_without_provider\n"));
			Assert.That(row, Does.Contain("rank: 57\n"), "rank 57 is reserved for this row (Orchestrator ruling 12-07: master tops at 53, HARV-CAP 54, UPGRADE-GATE 55/56)");
		}

		[Test]
		public void TheRowIsRegisteredAndTheSwitchIsAblatable()
		{
			Assert.That(AblationIds.EngRouteLearnedCap, Is.EqualTo("er_route_learned_cap"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("er_route_learned_cap"));

			var e = Engineer();
			Assert.That(e, Does.Contain("bool RouteLearnedCapOn => Info.LearnedRouteCalls && !ablateRouteLearnedCap.Off(player, AblationIds.EngRouteLearnedCap);"));
			Assert.That(e, Does.Contain("if (!RouteLearnedCapOn)\n\t\t\t\treturn Info.SafeRouteCallsPerTick;"), "off = the fixed ENG-ROUTE-01 cap");
		}

		[Test]
		public void TheKnobIsResolvedOncePerRefreshAndTheSearchPathOnlyReadsTheRolledCap()
		{
			var e = Engineer();
			Assert.That(e, Does.Contain("const int RouteCapRefreshTicks = 250;"));
			Assert.That(e, Does.Contain("if (routeCapResolvedAt != int.MinValue && tick - routeCapResolvedAt < RouteCapRefreshTicks)\n\t\t\t\treturn routeCapResolved;"));
			Assert.That(e, Does.Contain("EngineerRouteCap.Effective(routeKnobs, Info.SafeRouteCallsPerTick, Info.SafeRouteCallsHardCap)"));

			// The cap is rolled with the per-tick counter and compared after the roll: it is resolved at most once per world tick, from a cache.
			var start = e.IndexOf("List<CPos> SafeRoute(Actor capturer, Actor target, string caller = \"\",", StringComparison.Ordinal);
			var body = e.Substring(start, e.IndexOf("// CA parent verbatim, kept for MaxExposedRouteCells < 0", start, StringComparison.Ordinal) - start);
			var roll = body.IndexOf("routeCalls = 0;\n\t\t\t\t\trouteCallCap = RouteCallCap();", StringComparison.Ordinal);
			var compare = body.IndexOf("if (routeCalls >= (sneakRear.HasValue ? Math.Max(1, routeCallCap) : routeCallCap))", StringComparison.Ordinal);
			Assert.That(roll, Is.GreaterThan(0), "the cap is resolved where the per-tick counter rolls");
			Assert.That(compare, Is.GreaterThan(roll));
			Assert.That(body, Does.Not.Contain("Info.SafeRouteCallsHardCap"), "the hard cap is applied in the clamp, not at the call");
			Assert.That(body, Does.Not.Contain("RouteCapRefreshTicks"));
		}

		[Test]
		public void TheLearnedCapNeverChangesThePerSearchBudgetOrTheCapGate()
		{
			var e = Engineer();
			Assert.That(e, Does.Contain("if (budget && (sneakRear.HasValue || Info.SafeRouteCallsPerTick > 0))"), "SafeRouteCallsPerTick 0 still means no cap");
			Assert.That(e, Does.Contain("var limit = sneakRear.HasValue ? Math.Max(1, Info.SafeRouteExpansionBudget) : budget ? Info.SafeRouteExpansionBudget : 0;"), "the 2000-cell budget per search is untouched");
		}
	}
}
