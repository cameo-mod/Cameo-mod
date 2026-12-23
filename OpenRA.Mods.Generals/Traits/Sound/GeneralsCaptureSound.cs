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
	// The HijackDriver sound. Zero Hour plays AudioEvent HijackDriver at the vehicle when a Hijacker takes it (Voice.ini 3391-3400:
	// Attack = ihijweaa, Sounds = ihijhia ihijhib ihijhic, Type world shrouded everyone; ConvertToHijackedVehicleCrateCollide.cpp 187). The engine's one capture sound trait, CaptureNotification,
	// is a Speech notification to the two owners, not a sound at the vehicle, and the captor is disposed as the capture completes (CaptureActor.cs 120-134), so the sound has to sit on
	// the captured actor: CaptureActor calls INotifyCapture.OnCapture on it. This trait plays StartSounds at once and Sounds Delay ticks later (the retail Attack clip, then the event's own list),
	// only when the capture is of a type in CaptureTypes, and not while the actor is hidden by fog (retail "shrouded").
	[Desc("Plays a sound at the actor when it is captured by a capture of one of CaptureTypes: StartSounds at once, then one of Sounds after Delay ticks.")]
	public class GeneralsCaptureSoundInfo : ConditionalTraitInfo
	{
		[Desc("Capture types that play the sound (the capturer's Captures.CaptureTypes). Empty: every capture.")]
		public readonly BitSet<CaptureType> CaptureTypes = default;

		[Desc("Clip file names played at once; one is chosen at random.")]
		public readonly string[] StartSounds = Array.Empty<string>();

		[Desc("Clip file names played Delay ticks after the capture; one is chosen at random.")]
		public readonly string[] Sounds = Array.Empty<string>();

		[Desc("Ticks between StartSounds and Sounds (the length of the start clip).")]
		public readonly int Delay = 0;

		[Desc("Volume of the clips.")]
		public readonly float Volume = 1f;

		[Desc("Do not play while the actor is hidden from the local player by fog or shroud.")]
		public readonly bool OnlyWhenVisible = true;

		public override object Create(ActorInitializer init) { return new GeneralsCaptureSound(this); }
	}

	public class GeneralsCaptureSound : ConditionalTrait<GeneralsCaptureSoundInfo>, INotifyCapture, ITick
	{
		int pending = -1;

		public GeneralsCaptureSound(GeneralsCaptureSoundInfo info)
			: base(info) { }

		// No engine object in these, so a scratch test project can run them.
		public static bool TypeMatches(bool noFilter, bool overlaps)
		{
			return noFilter || overlaps;
		}

		public static string ChooseClip(string[] sounds, int roll)
		{
			if (sounds == null || sounds.Length == 0)
				return null;

			var i = roll % sounds.Length;
			return sounds[i < 0 ? i + sounds.Length : i];
		}

		// "now": the main clip plays in the same tick as the start clip (Delay <= 0 or no start clip); "later": it is scheduled; "none": nothing to schedule.
		public static string Schedule(bool hasStart, bool hasMain, int delay)
		{
			if (!hasMain)
				return "none";

			return hasStart && delay > 0 ? "later" : "now";
		}

		// The next value of the countdown: -1 is idle, a value above 0 counts down, 0 means play now.
		public static int Step(int pending)
		{
			return pending > 0 ? pending - 1 : pending;
		}

		// Only a viewer who can see the capture gets here, so the clip is rolled with the local generator: a draw from the synced one would desync the game.
		void Play(Actor self, string[] sounds)
		{
			var clip = ChooseClip(sounds, sounds.Length > 0 ? Game.CosmeticRandom.Next(sounds.Length) : 0);
			if (clip != null)
				Game.Sound.Play(SoundType.World, clip, self.CenterPosition, Info.Volume);
		}

		void INotifyCapture.OnCapture(Actor self, Actor captor, Player oldOwner, Player newOwner, BitSet<CaptureType> captureTypes)
		{
			if (IsTraitDisabled || !TypeMatches(Info.CaptureTypes.IsEmpty, Info.CaptureTypes.Overlaps(captureTypes)))
				return;

			if (Info.OnlyWhenVisible && self.World.FogObscures(self))
				return;

			Play(self, Info.StartSounds);
			switch (Schedule(Info.StartSounds.Length > 0, Info.Sounds.Length > 0, Info.Delay))
			{
				case "now":
					Play(self, Info.Sounds);
					break;
				case "later":
					pending = Info.Delay;
					break;
			}
		}

		void ITick.Tick(Actor self)
		{
			if (pending < 0)
				return;

			if (pending == 0)
			{
				pending = -1;
				if (!self.IsDead && self.IsInWorld)
					Play(self, Info.Sounds);

				return;
			}

			pending = Step(pending);
		}
	}
}
