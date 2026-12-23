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
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Zero Hour plays EVA VehicleStolen to the victim only, when a hijacker takes the vehicle",
		"(ConvertToHijackedVehicleCrateCollide.cpp 160 to 165, Eva.ini 2835). Plays Notification to the old owner, in the old owner's voice, when the",
		"capture's types meet Types (the hijack), so a driver kill followed by a capture of the empty vehicle (another capture type) says nothing. Silent",
		"when the old owner's Speech prefix is one of SilentPrefixes: Zero Hour's GLA line (Speech.ini 152, eglvehst.wav) is in no archive.")]
	public class VehicleStolenNoticeInfo : TraitInfo
	{
		[Desc("Capture types that count as stealing the vehicle.")]
		public readonly BitSet<CaptureType> Types = new("vehicle");

		[NotificationReference("Speech")]
		[Desc("Speech notification played to the old owner.")]
		public readonly string Notification = "UnitStolen";

		[Desc("Speech prefixes (audio/notifications.yaml Prefixes) of the sides that hear nothing.")]
		public readonly string[] SilentPrefixes = { "gla_" };

		public override object Create(ActorInitializer init) { return new VehicleStolenNotice(this); }
	}

	public class VehicleStolenNotice : INotifyCapture
	{
		readonly VehicleStolenNoticeInfo info;

		public VehicleStolenNotice(VehicleStolenNoticeInfo info)
		{
			this.info = info;
		}

		void INotifyCapture.OnCapture(Actor self, Actor captor, Player oldOwner, Player newOwner, BitSet<CaptureType> captureTypes)
		{
			if (oldOwner == null || oldOwner.NonCombatant || !captureTypes.Overlaps(info.Types))
				return;

			var faction = oldOwner.Faction.InternalName;
			if (self.World.Map.Rules.Notifications.TryGetValue("speech", out var speech) && speech != null
				&& speech.Prefixes.TryGetValue(faction, out var prefixes) && prefixes.Any(p => info.SilentPrefixes.Contains(p)))
				return;

			Game.Sound.PlayNotification(self.World.Map.Rules, oldOwner, "Speech", info.Notification, faction);
		}
	}
}
