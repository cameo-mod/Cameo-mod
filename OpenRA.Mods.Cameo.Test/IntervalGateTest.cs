#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>RR-DROP-FIX-01 Fix A: unit intervals are absolute due ticks, identical to the old per-call countdown while the module is ticked every tick.</summary>
	[TestFixture]
	public sealed class IntervalGateTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Module = "mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs";

		/// <summary>The pre-fix model, verbatim: decrement once per BotTick call (before ShouldBuild runs), remove at 0; SetUnitInterval stores the value.</summary>
		sealed class OldCountdown
		{
			readonly Dictionary<string, int> active = new();

			public void BotTick()
			{
				foreach (var i in active.ToList())
				{
					active[i.Key]--;
					if (active[i.Key] <= 0)
						active.Remove(i.Key);
				}
			}

			public void Set(string name, int ticks) => active[name] = ticks;

			public bool Blocks(string name) => active.ContainsKey(name);
		}

		[TestCase(0)]
		[TestCase(1)]
		[TestCase(2)]
		[TestCase(5)]
		[TestCase(100)]
		[TestCase(3125)]
		[TestCase(-3)]
		public void MatchesTheOldCountdownAtNEqualsOneForEveryTick(int ticks)
		{
			// N = 1: BotTick runs every world tick. Tick t0 = 40: decrement, then the build sets the interval.
			const int t0 = 40;
			var old = new OldCountdown();
			var gate = new IntervalGate();
			for (var now = 0; now < t0 + Math.Max(ticks, 0) + 10; now++)
			{
				old.BotTick();
				if (now == t0)
				{
					old.Set("mcv", ticks);
					gate.Set("mcv", now, ticks);
				}

				Assert.That(gate.Blocks("mcv", now), Is.EqualTo(old.Blocks("mcv")), $"V={ticks} tick={now}");
			}
		}

		[Test]
		public void ExactWindowIsTheNominalTickCount()
		{
			var gate = new IntervalGate();
			gate.Set("medic", 1000, 3000);
			Assert.That(gate.Blocks("medic", 1000), Is.True);
			Assert.That(gate.Blocks("medic", 3999), Is.True);
			Assert.That(gate.Blocks("medic", 4000), Is.False, "free at t + V, like the old countdown");
			Assert.That(gate.Blocks("other", 1000), Is.False);
		}

		[Test]
		public void AGatedBotKeepsTheNominalWindowWhereTheOldCountdownStretchedItNFold()
		{
			// 4v4: N = 8, the module is ticked once per 8 world ticks.
			const int n = 8;
			const int v = 100;
			var old = new OldCountdown();
			var gate = new IntervalGate();
			old.Set("raspy", v);
			gate.Set("raspy", 0, v);
			var oldFree = -1;
			var gateFree = -1;
			for (var now = n; now <= v * n + n; now += n)
			{
				old.BotTick();
				if (oldFree < 0 && !old.Blocks("raspy"))
					oldFree = now;

				if (gateFree < 0 && !gate.Blocks("raspy", now))
					gateFree = now;
			}

			Assert.That(oldFree, Is.EqualTo(v * n), "the old model: N times as long in world ticks");
			Assert.That(gateFree, Is.EqualTo(104), "the fix: free at the first visit at or after the nominal V ticks");
		}

		[Test]
		public void ThePreFixCountdownFreezesWhileNotTickedTheAbsoluteDueDoesNot()
		{
			// The documented divergence (design _02 section 2): a module that is not ticked for 100 ticks.
			var old = new OldCountdown();
			var gate = new IntervalGate();
			old.Set("hiptransport", 150);
			gate.Set("hiptransport", 0, 150);
			// ticks 1..100 not ticked: nothing decrements. Then ticked every tick from 101.
			Assert.That(gate.Blocks("hiptransport", 100), Is.True);
			Assert.That(gate.Blocks("hiptransport", 150), Is.False, "absolute due expires on schedule");
			for (var now = 101; now <= 150; now++)
				old.BotTick();

			Assert.That(old.Blocks("hiptransport"), Is.True, "the old countdown still has 100 ticks to go");
		}

		[Test]
		public void ClearForgetsEveryName()
		{
			var gate = new IntervalGate();
			gate.Set("a", 0, 10);
			gate.Clear();
			Assert.That(gate.Blocks("a", 1), Is.False);
		}

		[Test]
		public void TheRrDropAblationRowsAreStableLowerCaseIds()
		{
			Assert.That(AblationIds.RrUnitInterval, Is.EqualTo("rr_unit_interval"));
			Assert.That(AblationIds.RrRequestFirst, Is.EqualTo("rr_request_first"));
			Assert.That(AblationIds.RrBuildingInterval, Is.EqualTo("rr_building_interval"));
		}

		[Test]
		public void TheOnlyPerCallDecrementIsInsideTheAblatedBranch()
		{
			var lines = Source(Module).Split('\n');
			var decrements = Enumerable.Range(0, lines.Length).Where(i => lines[i].Contains("activeUnitIntervals[i.Key]--")).ToList();
			Assert.That(decrements, Has.Count.EqualTo(1));

			// the guard sits within the four lines above the decrement: if / { / foreach / {
			var guard = lines.Skip(decrements[0] - 4).Take(4).Select(l => l.Trim());
			Assert.That(guard, Does.Contain("if (!UnitIntervalAbsolute)"), "the countdown only runs on the ablated row");
		}

		[Test]
		public void TheIntervalIsStoredAsADueTickAndTheAccessorIsAblatable()
		{
			var text = Source(Module);
			Assert.That(text, Does.Contain("unitIntervalGate.Set(name, world.WorldTick, ticks);"));
			Assert.That(text, Does.Contain("bool UnitIntervalAbsolute => !ablateUnitInterval.Off(player, AblationIds.RrUnitInterval);"));
		}

		[Test]
		public void EveryRrDropLogLineAndHistogramIsInsideTheDevLoggingBlock()
		{
			var stack = new System.Collections.Generic.Stack<bool>();
			var hits = 0;
			foreach (var line in Source(Module).Split('\n'))
			{
				var t = line.Trim();
				if (t.StartsWith("#if", StringComparison.Ordinal))
					stack.Push(t == "#if CAMEO_DEV_LOGGING");
				else if (t.StartsWith("#endif", StringComparison.Ordinal))
					stack.Pop();

				if (line.Contains("RRDROP") || line.Contains("devRrGates") || line.Contains("devLastGate")
					|| line.Contains("DevNoteRrGate") || line.Contains("DevLogRrDrop") || line.Contains("DevRefusalGate") || line.Contains("DevShouldBuildGate"))
				{
					hits++;
					Assert.That(stack.Contains(true), Is.True, "outside #if CAMEO_DEV_LOGGING: " + t);
				}
			}

			Assert.That(hits, Is.GreaterThan(8));
		}
	}
}
