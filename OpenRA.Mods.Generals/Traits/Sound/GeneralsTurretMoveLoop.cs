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
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	// Zero Hour plays the per-object TurretMoveLoop sound while a turret turns (TurretAI.cpp 321, 729-732). Only OverlordTankTurretMoveLoop and NukeCannonTurretMoveLoop
	// have clips: an Attack part, a loop (loop all random) and a Decay part (SoundEffects.ini, Zero Hour 4084 and 4256). AmbientSound needs a condition and no stock trait grants
	// one while a turret turns, so this trait watches the Turreted trait's yaw tick to tick, plays the attack, starts the loop, and plays the decay when the turret has been still
	// for StopDelay ticks.
	[Desc("Plays an attack clip when the named turret starts turning, loops a clip while it turns, and plays a decay clip when it has stopped.")]
	public class GeneralsTurretMoveLoopInfo : ConditionalTraitInfo, Requires<TurretedInfo>
	{
		[Desc("Name of the Turreted trait to watch.")]
		public readonly string Turret = "primary";

		[Desc("Clips played as the turret starts to turn, one chosen at random.")]
		public readonly ImmutableArray<string> AttackSounds = ImmutableArray<string>.Empty;
		[Desc("Clips looped while the turret turns, one chosen at random.")]
		public readonly ImmutableArray<string> LoopSounds = ImmutableArray<string>.Empty;
		[Desc("Clips played when the turret stops turning, one chosen at random.")]
		public readonly ImmutableArray<string> DecaySounds = ImmutableArray<string>.Empty;

		[Desc("Ticks after the turn starts before the loop begins (the attack clip's length).")]
		public readonly int LoopDelay = 0;

		[Desc("Ticks without a yaw change before the turn counts as stopped.")]
		public readonly int StopDelay = 10;

		[Desc("Volume of the clips, 1 being the clip's own.")]
		public readonly float Volume = 1f;

		[Desc("Do the sounds play under shroud or fog.")]
		public readonly bool AudibleThroughFog = false;

		public override object Create(ActorInitializer init) { return new GeneralsTurretMoveLoop(init.Self, this); }
	}

	public class GeneralsTurretMoveLoop : ConditionalTrait<GeneralsTurretMoveLoopInfo>, ITick, INotifyRemovedFromWorld
	{
		[Flags]
		public enum Step
		{
			None = 0,
			Attack = 1,
			StartLoop = 2,
			StopLoop = 4,
			Decay = 8,
		}

		// The decision, with no engine object so a scratch test project can run it. Tick(turning) is called once per game tick.
		public sealed class Machine
		{
			readonly int loopDelay;
			readonly int stopDelay;
			bool active;
			bool looping;
			int wait;
			int still;

			public Machine(int loopDelay, int stopDelay)
			{
				this.loopDelay = Math.Max(0, loopDelay);
				this.stopDelay = Math.Max(1, stopDelay);
			}

			public bool Active => active;
			public bool Looping => looping;

			public Step Tick(bool turning)
			{
				var result = Step.None;
				if (!active)
				{
					if (!turning)
						return result;

					active = true;
					looping = false;
					still = 0;
					wait = loopDelay;
					result |= Step.Attack;
				}
				else
				{
					still = turning ? 0 : still + 1;
					if (!looping && wait > 0)
						wait--;
				}

				if (still >= stopDelay)
				{
					if (looping)
						result |= Step.StopLoop;

					result |= Step.Decay;
					active = false;
					looping = false;
					return result;
				}

				if (!looping && wait == 0)
				{
					looping = true;
					result |= Step.StartLoop;
				}

				return result;
			}

			// The actor leaves the world or the trait is disabled while active.
			public Step End()
			{
				if (!active)
					return Step.None;

				var result = looping ? Step.StopLoop : Step.None;
				result |= Step.Decay;
				active = false;
				looping = false;
				return result;
			}
		}

		readonly Machine machine;
		Turreted turret;
		WAngle lastYaw;
		bool haveYaw;
		ISound loop;

		public GeneralsTurretMoveLoop(Actor self, GeneralsTurretMoveLoopInfo info)
			: base(info)
		{
			machine = new Machine(info.LoopDelay, info.StopDelay);
		}

		protected override void Created(Actor self)
		{
			turret = self.TraitsImplementing<Turreted>().FirstOrDefault(t => t.Name == Info.Turret);
			base.Created(self);
		}

		bool Audible(Actor self)
		{
			if (Info.AudibleThroughFog)
				return true;

			var pos = self.CenterPosition;
			return !self.World.ShroudObscures(pos) && !self.World.FogObscures(pos);
		}

		void Apply(Actor self, Step s)
		{
			if ((s & Step.StopLoop) != 0 && loop != null)
			{
				Game.Sound.StopSound(loop);
				loop = null;
			}

			if ((s & Step.Attack) != 0 && Info.AttackSounds.Length > 0 && Audible(self))
				Game.Sound.Play(SoundType.World, Info.AttackSounds, self.World, self.CenterPosition, null, Info.Volume);

			if ((s & Step.StartLoop) != 0 && Info.LoopSounds.Length > 0)
			{
				var clip = Info.LoopSounds.RandomOrDefault(Game.CosmeticRandom);
				loop = Game.Sound.PlayLooped(SoundType.World, clip, self.CenterPosition, Audible(self) ? Info.Volume : 0f);
			}

			if ((s & Step.Decay) != 0 && Info.DecaySounds.Length > 0 && Audible(self))
				Game.Sound.Play(SoundType.World, Info.DecaySounds, self.World, self.CenterPosition, null, Info.Volume);
		}

		void ITick.Tick(Actor self)
		{
			if (IsTraitDisabled || turret == null)
				return;

			var yaw = turret.LocalOrientation.Yaw;
			var turning = haveYaw && yaw != lastYaw;
			lastYaw = yaw;
			haveYaw = true;

			Apply(self, machine.Tick(turning));

			if (loop != null)
			{
				loop.SetPosition(self.CenterPosition);
				loop.Volume = Audible(self) ? Info.Volume : 0f;
			}
		}

		protected override void TraitDisabled(Actor self)
		{
			Apply(self, machine.End());
			haveYaw = false;
		}

		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self)
		{
			Apply(self, machine.End());
		}
	}
}
