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

using System;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	// Zero Hour plays a few sounds at the moment something starts: the worker's mine-cleared sound (Weapon.ini 4632 WorkerMineDisarmingWeapon FireSound MineClearedByWorker),
	// the splatter of a vehicle whose pilot is killed (SoundEffects.ini SplatterVehiclePilotsBrain), the lock-on tick. The engine has no trait that plays a sound when a
	// condition is gained: ConditionalTrait calls TraitEnabled on that edge, and this trait plays there.
	[Desc("Plays a sound once each time RequiresCondition becomes true: one of Sounds at the actor, or the Voice phrase of the actor's voice set when the set has it.")]
	public class GeneralsConditionSoundInfo : ConditionalTraitInfo
	{
		[Desc("Clip file names (for example gminecla.aud); one is chosen at random each time and played at the actor's position.")]
		public readonly string[] Sounds = Array.Empty<string>();

		[VoiceReference]
		[Desc("Voice phrase played with the actor's voice set instead of Sounds. A phrase the set lacks plays nothing from here (it would throw in Sound.PlayPredefined); Sounds are used then.")]
		public readonly string Voice = null;

		[Desc("Volume of the clip.")]
		public readonly float Volume = 1f;

		[Desc("Play the clip as a 2D UI sound heard by every player instead of at the actor.")]
		public readonly bool Ui = false;

		[Desc("Play at most once per actor.")]
		public readonly bool OnlyOnce = false;

		[Desc("Play when the condition is already true as the actor enters the world (an actor created with the condition on). Off by default: spawning is not the event.")]
		public readonly bool PlayAtSpawn = false;

		[Desc("Minimum ticks between two plays (0: none), so a condition that flickers does not repeat the sound.")]
		public readonly int MinTicksBetween = 0;

		[Desc("Is a world clip (Sounds) heard under shroud or fog.")]
		public readonly bool AudibleThroughFog = true;

		public override object Create(ActorInitializer init) { return new GeneralsConditionSound(this); }
	}

	public class GeneralsConditionSound : ConditionalTrait<GeneralsConditionSoundInfo>, INotifyAddedToWorld
	{
		bool inWorld;
		bool played;
		int lastTick;

		public GeneralsConditionSound(GeneralsConditionSoundInfo info)
			: base(info) { }

		void INotifyAddedToWorld.AddedToWorld(Actor self)
		{
			inWorld = true;
		}

		// No engine object in these three, so a scratch test project can run them.
		public static bool ShouldPlay(bool inWorld, bool playAtSpawn, bool onlyOnce, bool alreadyPlayed, int minTicks, int now, int lastTick)
		{
			if (!inWorld && !playAtSpawn)
				return false;

			if (onlyOnce && alreadyPlayed)
				return false;

			if (minTicks > 0 && alreadyPlayed && now - lastTick < minTicks)
				return false;

			return true;
		}

		public static string ChooseClip(string[] sounds, int roll)
		{
			if (sounds == null || sounds.Length == 0)
				return null;

			var i = roll % sounds.Length;
			return sounds[i < 0 ? i + sounds.Length : i];
		}

		// "voice" when the phrase is set and the actor's set has it, "clip" when Sounds has an entry, otherwise "none".
		public static string Plan(string voice, Func<string, bool> has, string[] sounds)
		{
			if (voice != null && has(voice))
				return "voice";

			return sounds != null && sounds.Length > 0 ? "clip" : "none";
		}

		/// <summary>Whether the viewer of this machine hears a world clip at a spot. Only the sound asks.</summary>
		public static bool Heard(bool audibleThroughFog, bool shrouded, bool fogged)
		{
			return audibleThroughFog || (!shrouded && !fogged);
		}

		protected override void TraitEnabled(Actor self)
		{
			var now = self.World.WorldTick;
			if (!ShouldPlay(inWorld, Info.PlayAtSpawn, Info.OnlyOnce, played, Info.MinTicksBetween, now, lastTick))
				return;

			switch (Plan(Info.Voice, self.HasVoice, Info.Sounds))
			{
				case "voice":
					self.PlayVoice(Info.Voice);
					break;
				case "clip":
					// heard only, so the pick is this machine's own
					var clip = ChooseClip(Info.Sounds, Game.CosmeticRandom.Next(Info.Sounds.Length));
					var at = self.CenterPosition;
					if (Info.Ui)
						Game.Sound.Play(SoundType.UI, clip, Info.Volume);
					else if (Heard(Info.AudibleThroughFog, self.World.ShroudObscures(at), self.World.FogObscures(at)))
						Game.Sound.Play(SoundType.World, clip, at, Info.Volume);
					break;
				default:
					return;
			}

			played = true;
			lastTick = now;
		}
	}
}
