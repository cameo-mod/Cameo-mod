#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// L3 read proof (LEARN_READINESS_02_PLAN, LEARN_COUNCIL step-3 shape): an optional note side of an <see cref="IBotLearnedKnobs"/> provider. RefineryLearn.Resolve
	/// hands over the prior, the clamp bounds, the integer value as played and whether the learned value hit the clamp. It is called only in a DEV build
	/// (CAMEO_DEV_LOGGING), after the value is decided, and it never changes it.
	/// </summary>
	public interface IBotLearnReadNotes
	{
		void NoteResolved(string knob, int prior, int min, int max, int value, bool clampHit);
	}

	/// <summary>One resolved note in native units, with the fixed shift used for the multiplier.</summary>
	public interface IBotLearnShiftedReadNotes : IBotLearnReadNotes
	{
		void NoteShiftedResolved(string knob, int prior, int min, int max, int value, bool clampHit, int shift);
	}
}
