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
using System.Collections.Immutable;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	/// <summary>When one truck's skid is due, without the world (tested on its own).</summary>
	public sealed class GeneralsSkidClock
	{
		readonly int settle;
		readonly int gap;
		readonly int stopAfter;
		int straight;
		int wait;
		bool skidding;

		/// <summary>True on the one tick a skid that started is over: the truck has driven straight long enough.</summary>
		public bool Ended { get; private set; }

		public GeneralsSkidClock(int settle, int gap, int stopAfter = 2)
		{
			this.settle = Math.Max(1, settle);
			this.gap = Math.Max(0, gap);
			this.stopAfter = Math.Min(Math.Max(1, stopAfter), this.settle);
			straight = this.settle;
		}

		/// <summary>Called once a tick. turning: the truck is driving and its facing changed. True on the first tick of a turn that counts.</summary>
		public bool Tick(bool turning)
		{
			Ended = false;
			if (wait > 0)
				wait--;

			if (!turning)
			{
				if (straight < settle)
					straight++;

				if (skidding && straight >= stopAfter)
				{
					skidding = false;
					Ended = true;
				}

				return false;
			}

			var starts = straight >= settle && wait == 0;
			straight = 0;
			if (starts)
			{
				wait = gap;
				skidding = true;
			}

			return starts;
		}
	}

	[Desc("Plays a skid clip as the actor starts turning while it drives and cuts it when the turn ends: retail Zero Hour's TruckPowerslideSound",
		"(W3DTruckDraw.cpp starts it when a truck begins to turn and removes it when the turning stops). Sound only.")]
	public class GeneralsTruckSkidInfo : ConditionalTraitInfo, Requires<MobileInfo>
	{
		[Desc("Clips, one picked at random for each skid.")]
		public readonly ImmutableArray<string> Sounds = ImmutableArray<string>.Empty;

		[Desc("Ticks the actor drives straight before its next turn counts as a new skid.")]
		public readonly int SettleDelay = 10;

		[Desc("Shortest ticks between two skids of one actor.")]
		public readonly int MinInterval = 25;

		[Desc("Ticks without turning after which the skid is cut (retail cuts it at once).")]
		public readonly int StopDelay = 2;

		[Desc("Skids that can sound at once in a match (retail event Limit).")]
		public readonly int Limit = 2;

		[Desc("Ticks one skid counts against the limit: the length of a clip.")]
		public readonly int ClipLength = 65;

		[Desc("Volume of the clip, 1 is full.")]
		public readonly float Volume = 1f;

		[Desc("Do the sounds play under shroud or fog.")]
		public readonly bool AudibleThroughFog = false;

		public override object Create(ActorInitializer init) { return new GeneralsTruckSkid(this); }
	}

	public class GeneralsTruckSkid : ConditionalTrait<GeneralsTruckSkidInfo>, ITick, INotifyRemovedFromWorld
	{
		readonly GeneralsSkidClock clock;
		Mobile mobile;
		WAngle lastFacing;
		ISound playing;
		GeneralsSoundVoice voice;

		public GeneralsTruckSkid(GeneralsTruckSkidInfo info)
			: base(info)
		{
			clock = new GeneralsSkidClock(info.SettleDelay, info.MinInterval, info.StopDelay);
		}

		protected override void Created(Actor self)
		{
			mobile = self.Trait<Mobile>();
			lastFacing = mobile.Facing;
			base.Created(self);
		}

		void ITick.Tick(Actor self)
		{
			var facing = mobile.Facing;
			var turned = facing != lastFacing;
			lastFacing = facing;

			var starts = clock.Tick(turned && mobile.CurrentMovementTypes.HasMovementType(MovementType.Horizontal));
			if (clock.Ended || IsTraitDisabled)
				Stop(self.World);

			if (IsTraitDisabled || !starts)
				return;

			// sound only: nothing here changes the game
			var pos = self.CenterPosition;
			if (!Info.AudibleThroughFog && (self.World.ShroudObscures(pos) || self.World.FogObscures(pos)))
				return;

			// retail's event Limit, shared with the module's other limited sounds; first come, first heard
			var tick = self.World.WorldTick;
			var offer = new GeneralsSoundVoice { Until = tick + Info.ClipLength, Distance = 0 };
			if (!GeneralsSoundLimit.Of(self.World).Offer("skid", Info.Limit, tick, offer))
				return;

			var sound = Game.Sound.Play(SoundType.World, Info.Sounds, self.World, pos, null, Info.Volume);
			if (sound != null)
				offer.Silence = () => Game.Sound.StopSound(sound);

			playing = sound;
			voice = offer;
		}

		void Stop(World world)
		{
			if (playing != null)
				Game.Sound.StopSound(playing);

			// its place under the limit is free again
			if (voice != null)
				voice.Until = world.WorldTick;

			playing = null;
			voice = null;
		}

		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self)
		{
			Stop(self.World);
		}
	}
}
