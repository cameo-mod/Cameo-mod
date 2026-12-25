#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System.Collections.Immutable;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	// A Zero Hour AudioEvent loop has an Attack part played
	// once when the loop starts and a Decay part played once when it stops (SoundEffects.ini: UnderConstructionLoop 6723, gconlo1a / gconlo3a;
	// ParticleUplinkCannon_PowerupSoundLoop 3487, sparlo1a; ParticleUplinkCannon_GroundAnnihilationSoundLoop 3525, sparlo4a / sparlo4e).
	// AmbientSound has only the loop (AmbientSound.cs 22-36), so this trait plays the two ends on the same condition, and the AmbientSound's
	// Delay holds the loop back by the attack clip's length.
	[Desc("Plays an attack clip when the trait is enabled and a decay clip when it is disabled or the actor leaves the world while enabled.")]
	public class GeneralsLoopEndsInfo : ConditionalTraitInfo
	{
		[Desc("Clips played once when the loop starts, one chosen at random.")]
		public readonly ImmutableArray<string> AttackSounds = ImmutableArray<string>.Empty;
		[Desc("Clips played once when the loop stops, one chosen at random.")]
		public readonly ImmutableArray<string> DecaySounds = ImmutableArray<string>.Empty;
		[Desc("Volume of the clips, 1 being the clip's own.")]
		public readonly float Volume = 1f;

		[Desc("Do the sounds play under shroud or fog.")]
		public readonly bool AudibleThroughFog = false;

		public override object Create(ActorInitializer init) { return new GeneralsLoopEnds(this); }
	}

	public class GeneralsLoopEnds : ConditionalTrait<GeneralsLoopEndsInfo>, INotifyRemovedFromWorld
	{
		bool running;

		public GeneralsLoopEnds(GeneralsLoopEndsInfo info)
			: base(info) { }

		void PlayAt(Actor self, ImmutableArray<string> clips)
		{
			if (clips.Length == 0)
				return;

			var pos = self.CenterPosition;
			if (!Info.AudibleThroughFog && (self.World.ShroudObscures(pos) || self.World.FogObscures(pos)))
				return;

			Game.Sound.Play(SoundType.World, clips, self.World, pos, null, Info.Volume);
		}

		protected override void TraitEnabled(Actor self)
		{
			running = true;
			PlayAt(self, Info.AttackSounds);
		}

		void Decay(Actor self)
		{
			if (!running)
				return;

			running = false;
			PlayAt(self, Info.DecaySounds);
		}

		protected override void TraitDisabled(Actor self) { Decay(self); }

		// a loop still running when its actor goes (the beam ends, a building sold or destroyed under construction) decays too;
		// IsInWorld is already false here, so the position comes from CenterPosition as it was
		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self) { Decay(self); }
	}
}
