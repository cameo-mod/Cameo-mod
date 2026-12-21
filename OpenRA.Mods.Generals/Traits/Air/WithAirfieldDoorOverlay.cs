#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System.Collections.Generic;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Draws the hangar doors of a Generals airfield (retail ProductionUpdate NumDoorAnimations 4, one door per parking place). Door n is drawn from the sequence",
		"SequencePrefix + n (door1 to door4): its first frame is shut, its last frame open, and the frame follows GeneralsRunway.DoorOpenness of the place. A door",
		"sequence the image does not have is skipped.")]
	public class WithAirfieldDoorOverlayInfo : ConditionalTraitInfo, Requires<RenderSpritesInfo>, Requires<BodyOrientationInfo>, Requires<BuildingInfo>
	{
		[SequenceReference(null, true)]
		public readonly string SequencePrefix = "door";

		[Desc("Added to the doors' Z order.")]
		public readonly int ZOffset = 0;

		public override object Create(ActorInitializer init) { return new WithAirfieldDoorOverlay(init.Self, this); }
	}

	public class WithAirfieldDoorOverlay : ConditionalTrait<WithAirfieldDoorOverlayInfo>, INotifyDamageStateChanged, INotifyCreated
	{
		readonly List<(Animation Anim, int Place, string Name)> doors = new();
		readonly Actor self;
		readonly RenderSprites renderSprites;
		GeneralsRunway runway;

		public WithAirfieldDoorOverlay(Actor self, WithAirfieldDoorOverlayInfo info)
			: base(info)
		{
			this.self = self;
			renderSprites = self.Trait<RenderSprites>();
		}

		void INotifyCreated.Created(Actor self)
		{
			runway = self.TraitOrDefault<GeneralsRunway>();
			if (runway == null)
				return;

			var offset = self.Info.TraitInfo<BuildingInfo>().CenterOffset(self.World).Y + 512 + Info.ZOffset;
			for (var place = 0; place < runway.Info.Places.Length; place++)
			{
				var anim = new Animation(self.World, renderSprites.GetImage(self));
				var name = Info.SequencePrefix + (place + 1);
				if (!anim.HasSequence(name))
					continue;

				var p = place;
				anim.PlayFetchIndex(RenderSprites.NormalizeSequence(anim, self.GetDamageState(), name), () => Frame(anim, p));
				renderSprites.Add(new AnimationWithOffset(anim, null, () => IsTraitDisabled, offset));
				doors.Add((anim, place, name));
			}
		}

		int Frame(Animation anim, int place)
		{
			var length = anim.CurrentSequence?.Length ?? 1;
			return System.Math.Min(length - 1, (length - 1) * runway.DoorOpenness(place) / 1024);
		}

		void INotifyDamageStateChanged.DamageStateChanged(Actor self, AttackInfo e)
		{
			foreach (var d in doors)
				d.Anim.ReplaceAnim(RenderSprites.NormalizeSequence(d.Anim, e.DamageState, d.Name));
		}
	}
}
