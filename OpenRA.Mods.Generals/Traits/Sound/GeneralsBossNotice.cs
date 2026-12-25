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

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Announcer lines for a captured or sabotaged building, with their own lines for an owner who holds BossPrerequisites.",
		"Zero Hour plays the Ranger voice for the Boss General (RangerVoiceBuildingStolen, RangerVoiceBaseAttack). The Boss General is picked during the match,",
		"so the owner's faction cannot choose the voice: this replaces CaptureNotification and carries the InfiltratedNotification of the InfiltrateFor* traits.")]
	public class GeneralsBossNoticeInfo : TraitInfo
	{
		[Desc("Prerequisites an owner must hold, all of them, to hear the Boss notifications.")]
		public readonly string[] BossPrerequisites = { "china_branchpick_boss" };

		[NotificationReference("Speech")]
		[Desc("Speech notification to play to the new owner.")]
		public readonly string Notification = null;

		[FluentReference(optional: true)]
		[Desc("Text notification to display to the new owner.")]
		public readonly string TextNotification = null;

		[Desc("Play Notification with the voice of the new owner's faction.")]
		public readonly bool NewOwnerVoice = true;

		[NotificationReference("Speech")]
		[Desc("Speech notification to play to the old owner.")]
		public readonly string LoseNotification = null;

		[FluentReference(optional: true)]
		[Desc("Text notification to display to the old owner.")]
		public readonly string LoseTextNotification = null;

		[Desc("Play LoseNotification with the voice of the new owner's faction.")]
		public readonly bool LoseNewOwnerVoice = false;

		[NotificationReference("Speech")]
		[Desc("Played to the old owner instead of LoseNotification when that owner holds BossPrerequisites.")]
		public readonly string BossLoseNotification = null;

		[Desc("Infiltration types that count as a hit: the Types of the InfiltrateFor* trait on the same actor, whose Info classes are internal to their assembly.")]
		public readonly BitSet<TargetableType> InfiltrationTypes = new BitSet<TargetableType>("SpyInfiltrate");

		[NotificationReference("Speech")]
		[Desc("Speech notification to play to the owner when an infiltrator hits the building.")]
		public readonly string InfiltratedNotification = null;

		[NotificationReference("Speech")]
		[Desc("Played to the owner instead of InfiltratedNotification when the owner holds BossPrerequisites.")]
		public readonly string BossInfiltratedNotification = null;

		public override object Create(ActorInitializer init) { return new GeneralsBossNotice(init.Self, this); }
	}

	public class GeneralsBossNotice : INotifyCapture, INotifyInfiltrated
	{
		/// <summary>The notification set has no prefix for this name, so a clip is played under its own file name (SoundInfo prefix lookup).</summary>
		public const string BossVoice = "generalsboss";

		readonly GeneralsBossNoticeInfo info;

		public GeneralsBossNotice(Actor self, GeneralsBossNoticeInfo info)
		{
			this.info = info;
		}

		/// <summary>The notification to play and the voice (faction) it is played with: the Boss one with no prefix when the owner is the Boss and one is given, otherwise the ordinary one with the given voice.</summary>
		public static (string Notification, string Voice) Choose(bool bossOwner, string ordinary, string boss, string ordinaryVoice)
		{
			return bossOwner && !string.IsNullOrEmpty(boss) ? (boss, BossVoice) : (ordinary, ordinaryVoice);
		}

		/// <summary>Whether an infiltration of the given types is one this actor's stock infiltration traits accept.</summary>
		public static bool Accepts(BitSet<TargetableType> types, BitSet<TargetableType> accepted)
		{
			return types.Overlaps(accepted);
		}

		bool IsBoss(Player owner)
		{
			if (info.BossPrerequisites.Length == 0)
				return false;

			var tree = owner.PlayerActor.TraitOrDefault<TechTree>();
			return tree != null && tree.HasPrerequisites(info.BossPrerequisites);
		}

		void INotifyCapture.OnCapture(Actor self, Actor captor, Player oldOwner, Player newOwner, BitSet<CaptureType> captureTypes)
		{
			var faction = info.NewOwnerVoice ? newOwner.Faction.InternalName : oldOwner.Faction.InternalName;
			Game.Sound.PlayNotification(self.World.Map.Rules, newOwner, "Speech", info.Notification, faction);
			TextNotificationsManager.AddTransientLine(newOwner, info.TextNotification);

			var loseFaction = info.LoseNewOwnerVoice ? newOwner.Faction.InternalName : oldOwner.Faction.InternalName;
			var (lose, voice) = Choose(IsBoss(oldOwner), info.LoseNotification, info.BossLoseNotification, loseFaction);
			Game.Sound.PlayNotification(self.World.Map.Rules, oldOwner, "Speech", lose, voice);
			TextNotificationsManager.AddTransientLine(oldOwner, info.LoseTextNotification);
		}

		void INotifyInfiltrated.Infiltrated(Actor self, Actor infiltrator, BitSet<TargetableType> types)
		{
			if (!Accepts(types, info.InfiltrationTypes))
				return;

			var (note, voice) = Choose(IsBoss(self.Owner), info.InfiltratedNotification, info.BossInfiltratedNotification, self.Owner.Faction.InternalName);
			if (note != null)
				Game.Sound.PlayNotification(self.World.Map.Rules, self.Owner, "Speech", note, voice);
		}
	}
}
