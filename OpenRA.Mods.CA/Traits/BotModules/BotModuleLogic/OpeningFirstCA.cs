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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// C1 (DESIGN_05 section 5-6): the opening's walk order. Once the opening's start tick has passed, S3Opening is offered before the planner wants of
	/// the S2b step (Pipeline01Stages). Pure: no wiring here. The start tick is the learned desired completion tick of the first armed mobile unit, less the
	/// observed Building queue wait (seeded at SeedObservedWait until observed), never below 0. Off in code; armed in yaml behind the switch.
	/// </summary>
	public static class OpeningFirstCA
	{
		public const string DesiredKnob = "opening.desired_completion_tick.first_armed_unit";
		public const int MinDesired = 300;
		public const int MaxDesired = 2000;
		public const int PriorDesired = 600;
		public const int SeedObservedWait = 600;
		public const int MaxObservedWait = 1500;

		/// <summary>The tick the opening starts: desired completion less the observed queue wait (clamped to 0..MaxObservedWait), never below 0.</summary>
		public static int StartTick(int desiredCompletionTick, int observedWait) =>
			Math.Max(0, desiredCompletionTick - Math.Clamp(observedWait, 0, MaxObservedWait));

		/// <summary>True when the switch is on and the opening's start tick has passed: S3Opening is then offered before the S2b planner wants.</summary>
		public static bool OpeningFirst(bool switchOn, int tick, int startTick) => switchOn && tick >= startTick;
	}
}
