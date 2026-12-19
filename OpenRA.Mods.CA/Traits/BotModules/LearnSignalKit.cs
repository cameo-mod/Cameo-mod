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
using System.Diagnostics;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// LEARN_READINESS_02 step L1, the signal kit. The pure rules a learning signal is built from; compiled in every build (they hold no state) so the rules can be tested on their own.
	/// A signal is the signed, bounded outcome of ONE knob in ONE game, in [-1, 1], positive = the knob's value should rise, null = no evidence (the estimate is kept).
	/// </summary>
	public static class LearnRule
	{
		/// <summary>The most knobs one <see cref="LearnSignalSet"/> holds (a module hands over a handful, never a family).</summary>
		public const int MaxKnobsPerSet = 16;

		/// <summary>A counter never exceeds this (no overflow in a very long game).</summary>
		public const int CounterCap = 1 << 30;

		/// <summary>One note adds at most this much (a weight is a value or a count, never a tick total of a whole game).</summary>
		public const int MaxWeight = 1 << 20;

		/// <summary>The knob ids the fitter stores: lower-case letters, digits, '_' and '.', at most 96 long, and no "__" (the snapshot key is personality__knob).</summary>
		public static bool ValidKnob(string knob)
		{
			if (string.IsNullOrEmpty(knob) || knob.Length > 96 || knob.Contains("__", StringComparison.Ordinal))
				return false;

			foreach (var c in knob)
				if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '.'))
					return false;

			return true;
		}

		/// <summary>A counter plus a weight: a non-positive weight adds nothing, a weight is cut at <see cref="MaxWeight"/>, the sum saturates at <see cref="CounterCap"/>.</summary>
		public static int Add(int counter, int weight)
		{
			if (weight <= 0)
				return counter;

			return (int)Math.Min(CounterCap, (long)counter + Math.Min(weight, MaxWeight));
		}

		/// <summary>
		/// The balance rule: (raise - lower) / (raise + lower) in [-1, 1], null while the evidence (raise + lower) is below <paramref name="minEvidence"/> (at least 1). The same form as
		/// crawl.parity_floor_pct's FloorSignal; the evidence floor is a safety budget (a signal of two events must not move a knob).
		/// </summary>
		public static double? Balance(int raise, int lower, int minEvidence)
		{
			var total = (long)raise + lower;
			if (total <= 0 || total < Math.Max(1, minEvidence))
				return null;

			return Clamp(((long)raise - lower) / (double)total);
		}

		/// <summary>The bound of every signal: NaN and infinity are no evidence (null), the rest is cut to [-1, 1].</summary>
		public static double? Clamp(double? value) =>
			value is double v && !double.IsNaN(v) && !double.IsInfinity(v) ? Math.Max(-1.0, Math.Min(1.0, v)) : null;

		static double Clamp(double v) => Math.Max(-1.0, Math.Min(1.0, v));
	}

	/// <summary>
	/// One knob's evidence in one game: two bounded counters, raise and lower. The module notes at an EXISTING decision point (<c>knob.Raise()</c>, <c>knob.Lower(value)</c>): never per tick, no world
	/// scan. Release build: the type holds no field and both calls are compiled out at the call site (Conditional), so a release game keeps no counter and runs no note.
	/// </summary>
	public sealed class LearnKnob
	{
		public string Name { get; }

#if CAMEO_DEV_LOGGING
		int raise;
		int lower;
		int raiseEvents;
		int lowerEvents;
		readonly int minEvidence;
		readonly Func<bool> armed;
		readonly Func<LearnGameEnd, double?> rule;

		internal LearnKnob(string name, int minEvidence, Func<bool> armed, Func<LearnGameEnd, double?> rule)
		{
			Name = name;
			this.minEvidence = minEvidence;
			this.armed = armed;
			this.rule = rule;
		}

		public int RaiseCount => raise;
		public int LowerCount => lower;

		/// <summary>MAPFEAT-N3-EVENTS-01: how many raise / lower NOTES the game made (one per call with a positive weight, whatever the weight). RaiseCount / LowerCount add the weights (a weight can be a unit
		/// cost), so they are evidence mass for the balance rule; the exposure record's <c>events</c> are note counts, the sample size the council weighs a record by. With weight 1 notes the two are equal.</summary>
		public int RaiseEvents => raiseEvents;
		public int LowerEvents => lowerEvents;

		/// <summary>The per-game <c>events</c> of this knob for the exposure record: its note counts, or null when nothing was counted (a custom-rule knob that never noted: its evidence is its own counters, not ours).
		/// A balance-form knob that noted nothing reports (0, 0): it acted and saw no event, which is information.</summary>
		internal (int Up, int Down)? Events => rule != null && raiseEvents == 0 && lowerEvents == 0 ? null : (raiseEvents, lowerEvents);

		/// <summary>The knob's feature acted in this game (its switch is on); a knob that never acted hands over nothing.</summary>
		internal bool IsArmed => armed == null || armed();

		/// <summary>This game's signal: the custom rule when one was declared, else the balance of the two counters. Clamped; null = no evidence.</summary>
		internal double? Evaluate(in LearnGameEnd end) => LearnRule.Clamp(rule != null ? rule(end) : LearnRule.Balance(raise, lower, minEvidence));
#else
		internal LearnKnob(string name)
		{
			Name = name;
		}
#endif

		/// <summary>The evidence says the knob should rise (weight 1 = one event, or a value such as a unit cost).</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		public void Raise(int weight = 1)
		{
#if CAMEO_DEV_LOGGING
			raise = LearnRule.Add(raise, weight);
			if (weight > 0)
				raiseEvents = (int)Math.Min(LearnRule.CounterCap, (long)raiseEvents + 1);
#endif
		}

		/// <summary>The evidence says the knob should fall.</summary>
		[Conditional("CAMEO_DEV_LOGGING")]
		public void Lower(int weight = 1)
		{
#if CAMEO_DEV_LOGGING
			lower = LearnRule.Add(lower, weight);
			if (weight > 0)
				lowerEvents = (int)Math.Min(LearnRule.CounterCap, (long)lowerEvents + 1);
#endif
		}
	}

	/// <summary>
	/// The knobs of one module on one seat. A module holds ONE field <c>readonly LearnSignalSet learn = new();</c>, declares its knobs once (<see cref="Declare"/> / <see cref="DeclareRule"/>), notes evidence at
	/// its decision points, and implements <see cref="IBotLearnSignals"/> in a DEV-only partial with one line: <c>learn.Collect(end, into)</c>. Counters live in the module instance: per world and per
	/// seat, no static. At most <see cref="LearnRule.MaxKnobsPerSet"/> knobs; a knob is declared once, at load. Collect runs once per game, from the DEV game-over hook, never on the tick path.
	/// Release build: Declare answers an inert knob, Collect adds nothing, nothing is stored.
	/// <para>
	/// RULE FOR EVERY PRODUCER (Orchestrator ruling 2026-12-19, MAPFEAT-N3-EVENTS-01): the <c>events</c> of an exposure record are an OBSERVATION COUNT (how many times the knob's feature saw a case), never a
	/// weight sum, because the council weighs a record by its sample size. A kit knob gets it for free: <see cref="LearnKnob.Events"/> counts notes. A producer outside the kit passes
	/// <c>new LearnSignal(knob, value, (up, down))</c> with its own counts of cases. A knob that never noted reports no events (null): "no events" means "nothing counted", and a zero pair means "it acted
	/// and saw nothing". Never pass a sum of costs, ticks or values as an event count.
	/// </para>
	/// </summary>
	public sealed class LearnSignalSet
	{
#if CAMEO_DEV_LOGGING
		readonly List<LearnKnob> knobs = new(4);

		/// <summary>Declarations refused (an invalid knob id or a full set): a programming error, visible to tests and logs, never a crash.</summary>
		public int Refused { get; private set; }

		/// <summary>Review R1: custom rules (or armed tests) that threw at collect; each counts as no evidence for that knob and never escapes the game-over hook.</summary>
		public int RuleFaults { get; private set; }

		public int Count => knobs.Count;
#endif

		/// <summary>
		/// A knob whose signal is the balance of its raise / lower counters (<see cref="LearnRule.Balance"/>) with an evidence floor. <paramref name="armed"/> is asked once, at collect: false = the
		/// feature did not act (switch off) and the knob hands over nothing. The same knob id twice answers the first declaration.
		/// </summary>
		public LearnKnob Declare(string knob, int minEvidence, Func<bool> armed) => Add(knob, minEvidence, armed, null);

		/// <summary>A knob with its own rule from the module's counters at game end (use only when the balance form does not fit); the result is clamped, NaN is no evidence.</summary>
		public LearnKnob DeclareRule(string knob, Func<bool> armed, Func<LearnGameEnd, double?> rule)
		{
			if (rule != null)
				return Add(knob, 1, armed, rule);

			// No rule is a programming error: refused (counted in DEV), the caller still gets a knob whose notes do nothing.
#if CAMEO_DEV_LOGGING
			Refused++;
			return new LearnKnob(knob, 1, () => false, null);
#else
			return new LearnKnob(knob);
#endif
		}

		LearnKnob Add(string knob, int minEvidence, Func<bool> armed, Func<LearnGameEnd, double?> rule)
		{
#if CAMEO_DEV_LOGGING
			foreach (var k in knobs)
				if (string.Equals(k.Name, knob, StringComparison.Ordinal))
					return k;

			var made = new LearnKnob(knob, Math.Max(1, minEvidence), armed, rule);
			if (!LearnRule.ValidKnob(knob) || knobs.Count >= LearnRule.MaxKnobsPerSet)
			{
				Refused++;
				return made;
			}

			knobs.Add(made);
			return made;
#else
			return new LearnKnob(knob);
#endif
		}

		/// <summary>One <see cref="LearnSignal"/> per armed knob, in declaration order. DEV only; no I/O, no world access. A rule or armed test that throws gives a null signal, never an exception.</summary>
		public void Collect(in LearnGameEnd end, ICollection<LearnSignal> into)
		{
#if CAMEO_DEV_LOGGING
			foreach (var k in knobs)
			{
				double? value;
				try
				{
					if (!k.IsArmed)
						continue;

					value = k.Evaluate(end);
				}
				catch (Exception)
				{
					// A module's rule is foreign code in the game-over hook: a fault is no evidence for that knob (null), counted, and the other knobs still hand over theirs.
					RuleFaults++;
					value = null;
				}

				into.Add(new LearnSignal(k.Name, value, k.Events));
			}
#endif
		}
	}
}
