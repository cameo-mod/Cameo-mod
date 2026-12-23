#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	// REF2-FIRST-HOLD-02: the module side. One clock per player, shared by every building queue; the ceiling is the learned ref2.hold_max_ticks. See Ref2Hold02.
	public partial class BaseBuilderBotModuleCA
	{
		AblationLatch ablateRef2Hold02;
		IBotLearnedKnobs ref2Hold02Knobs;
		bool ref2Hold02KnobsResolved;

		public bool Ref2Hold02Armed => Info.Ref2Hold02 && switchesActive && !ablateRef2Hold02.Off(player, AblationIds.Ref2Hold02);

		/// <summary>The tick the running hold first refused a start; -1 = no hold running.</summary>
		public int Ref2Hold02Since = -1;

		/// <summary>The ceiling as last read by a decision; the report repeats it and reads no knob. 0 = never read.</summary>
		public int Ref2Hold02LastCeiling;

		/// <summary>The learned ceiling of one hold. Read only where a hold is being decided or ended.</summary>
		public int Ref2Hold02CeilingTicks()
		{
			if (!ref2Hold02KnobsResolved)
			{
				ref2Hold02Knobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				ref2Hold02KnobsResolved = true;
			}

			Ref2Hold02LastCeiling = RefineryLearn.Resolve(ref2Hold02Knobs, Ref2Hold02.CeilingKnob, Ref2Hold02.CeilingPrior, Ref2Hold02.CeilingMin, Ref2Hold02.CeilingMax);
			return Ref2Hold02LastCeiling;
		}

		// Called for every accepted building start. Without a running hold nothing is read.
		void NoteRef2Hold02Start()
		{
			if (Ref2Hold02Since >= 0)
				Ref2Hold02Since = Ref2Hold02.AfterStart(Ref2Hold02Since, world.WorldTick, Ref2Hold02CeilingTicks());
		}
	}
}
