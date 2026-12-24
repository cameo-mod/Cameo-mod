#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;

namespace OpenRA.Mods.CA.Traits
{
	// MCV-ONLY-FACTORY-01 (ARMY_SMALL_CAUSE ac8cad0b proposal 2; Orchestrator ruling B, 12-23). In the build 4 games the only vehicle factory spent more than half of its time on
	// harvesters and MCVs while the army was being lost. The rule holds only the START of an expansion MCV, only with one factory, and for a limited time.
	public static partial class AblationIds
	{
		public const string McvOnlyFactory01 = "mcv_only_factory_01";
	}
	/// <summary>The enemy army values the bot's own memory held at the last samples. The bot sees an army in flashes: a single sample can read 0 between two sightings of the same army, so
	/// the highest sample of the window counts, and when that one is too old the next highest still counts.</summary>
	public sealed class McvSeenArmyCA
	{
		// 1500 / 250 + 1: the window includes both of its ends.
		public const int Size = 7;

		readonly (long Value, int Tick)[] samples = new (long Value, int Tick)[Size];
		int next;
		int count;

		public void Add(long seen, int now)
		{
			samples[next] = (Math.Max(0, seen), now);
			next = (next + 1) % Size;
			count = Math.Min(count + 1, Size);
		}

		/// <summary>The highest sample that is at most <paramref name="window"/> ticks old at <paramref name="now"/>; 0 without one.</summary>
		public long Peak(int now, int window)
		{
			long peak = 0;
			for (var i = 0; i < count; i++)
				if ((long)now - samples[i].Tick <= window)
					peak = Math.Max(peak, samples[i].Value);

			return peak;
		}
	}

	public static class McvOnlyFactoryCA
	{
		/// <summary>The own army is weaker than this seat's share of the enemy army seen. Multiplied, not divided, so a remainder still counts.</summary>
		public static bool ArmyBehind(long own, long seenPeak, int seats) => own * Math.Max(1, seats) < seenPeak;

		/// <summary>The hold is wanted: one factory only, and either the army is behind or the bank is empty while the base is under attack.</summary>
		public static bool Wanted(int producers, bool armyBehind, bool emptyUnderAttack) => producers == 1 && (armyBehind || emptyUnderAttack);

		/// <summary>
		/// One consult of the hold. <paramref name="since"/> is the start of the episode, -1 for none. An episode holds for <paramref name="maxHold"/> ticks from its start. Neither a gap
		/// nor a silence extends or restarts it: only the actual start of an MCV ends the episode, so one MCV is held once.
		/// </summary>
		public static bool Holds(ref int since, int lastMcvStart, int now, bool wanted, int maxHold)
		{
			if (since >= 0 && lastMcvStart >= since)
				since = -1;

			if (!wanted)
				return false;

			if (since < 0)
				since = now;

			return now - since < maxHold;
		}

		/// <summary>
		/// The last consult held the MCV and that still counts now, between two consults: at most <paramref name="service"/> ticks later, never past the end of the episode and never after
		/// the start of an MCV. <paramref name="heldTick"/> is int.MinValue when the last consult opened the gate.
		/// </summary>
		public static bool StillHeld(int heldTick, int since, int lastMcvStart, int now, int maxHold, int service) =>
			since >= 0 && lastMcvStart < since && now - since < maxHold && (long)now - heldTick <= service;

		/// <summary>A harvester above the learned value norm waits while the MCV is held. Below the norm it never waits here.</summary>
		public static bool HarvesterWaits(bool holding, long live, long queued, long norm) => holding && !HarvesterValueDemandCA.Due(live, queued, norm);
	}
}
