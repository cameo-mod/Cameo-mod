#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// P1 coverage cache S1 (design 77ced8db, addendum 01 6d7a6559): the pure skip rule of the planner's coverage input step.
	/// The step is rebuilt only when an input changed since the last full build: the epoch (actor add / remove edges), the poll
	/// (RefDemandOn, N1) or any cached actor that is dead, gone, moved, whose dock enabled state or whose spreader state flipped (F2; the dock
	/// states are compared one by one, not folded, so no collision can hide a change).
	/// No world, no state: a test needs no actors.
	/// </summary>
	public static class CoverageInputEpoch
	{
		/// <summary>True only when a full build exists and nothing it read has changed.</summary>
		public static bool CanSkip(bool built, int epoch, int lastEpoch, long poll, long lastPoll, bool anyGone) =>
			built && epoch == lastEpoch && poll == lastPoll && !anyGone;

		/// <summary>Folds one bool into the poll value, in order (base 3, so the sequence maps to one value). Zero allocation.</summary>
		public static long Fold(long poll, bool value) => unchecked(poll * 3 + (value ? 2 : 1));
	}
}
