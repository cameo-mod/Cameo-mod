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
using System.Linq;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	// Zero Hour's tunnel plays
	// SoundEnter = GarrisonEnter at the tunnel a unit goes into and SoundExit = GarrisonExit at the tunnel it comes out of (FactionBuilding.ini
	// 15054-15055; SoundEffects.ini 595-613). Ours moves the unit with EnterTeleportNetwork, which calls SetPosition straight to the exit cell and
	// sends no notification (OpenRA.Mods.AS EnterTeleportNetwork.cs 36-114). This trait reads that jump on the unit itself: Mobile notifies
	// INotifyCenterPositionChanged on every position set (Mobile.cs 510-524). A jump longer than MinJump, made while the unit's activity chain
	// runs EnterTeleportNetwork (the AS class is internal, so it is matched by its full name), from within EntranceRange of an allied
	// TeleportNetwork actor to within ExitRange of another plays the two sounds. A chronoshift or any other jump is not a tunnel trip and plays
	// nothing. It issues and changes no order. A unit that left the world (a transport's cargo) starts over when it comes back.
	[Desc("Plays the Zero Hour tunnel enter and exit sounds when the unit is moved through a TeleportNetwork.")]
	public class GeneralsTunnelSoundsInfo : TraitInfo
	{
		[Desc("Clips played at the tunnel a unit goes into, one chosen at random.")]
		public readonly ImmutableArray<string> EnterSounds = ImmutableArray<string>.Empty;
		[Desc("Clips played at the tunnel a unit comes out of, one chosen at random.")]
		public readonly ImmutableArray<string> ExitSounds = ImmutableArray<string>.Empty;
		[Desc("Volume of EnterSounds, 1 being the clip's own.")]
		public readonly float EnterVolume = 0.7f;
		[Desc("Volume of ExitSounds, 1 being the clip's own.")]
		public readonly float ExitVolume = 0.8f;

		[Desc("A position change longer than this is a teleport.")]
		public readonly WDist MinJump = WDist.FromCells(2);

		[Desc("How near a TeleportNetwork actor the unit was before the jump.")]
		public readonly WDist EntranceRange = WDist.FromCells(4);

		[Desc("How near a TeleportNetwork actor the unit is after the jump.")]
		public readonly WDist ExitRange = WDist.FromCells(4);

		public override object Create(ActorInitializer init) { return new GeneralsTunnelSounds(this); }
	}

	public class GeneralsTunnelSounds : INotifyCenterPositionChanged, INotifyAddedToWorld, INotifyRemovedFromWorld, INotifyEnteredSharedCargo, INotifyExitedSharedCargo
	{
		readonly GeneralsTunnelSoundsInfo info;
		WPos last;
		bool known;

		public GeneralsTunnelSounds(GeneralsTunnelSoundsInfo info) { this.info = info; }

		void INotifyAddedToWorld.AddedToWorld(Actor self)
		{
			last = self.CenterPosition;
			known = true;
		}

		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self) { known = false; }

		// A shared tunnel (SharedCargo) takes the unit out of the world and puts it back at the tunnel that unloads it
		void INotifyEnteredSharedCargo.OnEnteredSharedCargo(Actor self, Actor tunnel) { Play(self, info.EnterSounds, tunnel.CenterPosition, info.EnterVolume); }

		void INotifyExitedSharedCargo.OnExitedSharedCargo(Actor self, Actor tunnel) { Play(self, info.ExitSounds, tunnel.CenterPosition, info.ExitVolume); }

		const string TunnelActivity = "OpenRA.Mods.AS.Activities.EnterTeleportNetwork";

		static bool InTunnelActivity(Actor self)
		{
			for (var act = self.CurrentActivity; act != null; act = act.ChildActivity)
				if (act.GetType().FullName == TunnelActivity)
					return true;

			return false;
		}

		static Actor NetworkNear(Actor self, WPos pos, WDist range, Actor not)
		{
			return self.World.FindActorsInCircle(pos, range)
				.Where(a => a != not && !a.IsDead && a.IsInWorld && a.Owner.IsAlliedWith(self.Owner) && a.Info.HasTraitInfo<TeleportNetworkInfo>())
				.OrderBy(a => (a.CenterPosition - pos).HorizontalLengthSquared)
				.FirstOrDefault();
		}

		void Play(Actor self, ImmutableArray<string> clips, WPos pos, float volume)
		{
			if (clips.Length == 0 || self.World.ShroudObscures(pos))
				return;

			Game.Sound.Play(SoundType.World, clips, self.World, pos, null, volume);
		}

		void INotifyCenterPositionChanged.CenterPositionChanged(Actor self, byte oldLayer, byte newLayer)
		{
			var pos = self.CenterPosition;
			var from = last;
			var wasKnown = known;
			last = pos;
			known = self.IsInWorld;

			if (!wasKnown || !self.IsInWorld || (pos - from).HorizontalLengthSquared <= info.MinJump.LengthSquared || !InTunnelActivity(self))
				return;

			var entrance = NetworkNear(self, from, info.EntranceRange, null);
			if (entrance == null)
				return;

			var exit = NetworkNear(self, pos, info.ExitRange, entrance);
			if (exit == null)
				return;

			Play(self, info.EnterSounds, entrance.CenterPosition, info.EnterVolume);
			Play(self, info.ExitSounds, exit.CenterPosition, info.ExitVolume);
		}
	}
}
