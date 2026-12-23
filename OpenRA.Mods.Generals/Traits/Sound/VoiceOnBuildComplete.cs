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

using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Zero Hour: when a dozer or worker finishes a structure, the builder says its BuildComplete line",
		"(Voice.ini 1023 DozerUSAVoiceBuildComplete, 2345 DozerChinaVoiceBuildComplete, 3229 WorkerVoiceBuildComplete), heard by the owner only.",
		"Set RequiresCondition to the condition the make animation grants while the structure builds (build-incomplete). One of Sounds plays to the owner",
		"the first time that condition ends, only when it was granted at the structure's creation (a placed structure, not one placed by the map), and not",
		"when the condition ends because the structure is being sold or packed up.")]
	public class VoiceOnBuildCompleteInfo : ConditionalTraitInfo
	{
		[FieldLoader.Require]
		[Desc("Clips, one picked at random.")]
		public readonly string[] Sounds = null;

		public override object Create(ActorInitializer init) { return new VoiceOnBuildComplete(init, this); }
	}

	public class VoiceOnBuildComplete : ConditionalTrait<VoiceOnBuildCompleteInfo>, INotifySold, INotifyTransform
	{
		readonly int createdTick;
		bool seen, armed, leaving;

		public VoiceOnBuildComplete(ActorInitializer init, VoiceOnBuildCompleteInfo info)
			: base(info)
		{
			createdTick = init.World.WorldTick;
		}

		// RequiresCondition is the building condition, so "enabled" means "under construction" here.
		protected override void TraitEnabled(Actor self)
		{
			if (seen)
				return;

			seen = true;
			armed = self.World.WorldTick - createdTick <= 1;
		}

		protected override void TraitDisabled(Actor self)
		{
			if (!armed || leaving || self.IsDead || !self.IsInWorld)
				return;

			armed = false;
			var clip = Info.Sounds.RandomOrDefault(Game.CosmeticRandom);
			if (!string.IsNullOrEmpty(clip))
				Game.Sound.PlayToPlayer(SoundType.UI, self.Owner, clip);
		}

		void INotifySold.Selling(Actor self) { leaving = true; }
		void INotifySold.Sold(Actor self) { }
		void INotifyTransform.BeforeTransform(Actor self) { leaving = true; }
		void INotifyTransform.OnTransform(Actor self) { }
		void INotifyTransform.AfterTransform(Actor self) { }
	}
}
