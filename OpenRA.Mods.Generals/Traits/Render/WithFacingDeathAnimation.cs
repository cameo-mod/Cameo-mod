#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License.
 * For more information, see COPYING.
 */
#endregion

using System.Linq;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Draws the death animation at the facing the actor had when it died.")]
	public sealed class WithFacingDeathAnimationInfo : WithDeathAnimationInfo
	{
		public override object Create(ActorInitializer init) { return new WithFacingDeathAnimation(init.Self, this); }
	}

	// WithDeathAnimation's notifications and spawn method are non-virtual.
	// Use its Info to retain the engine's rules fields, and mirror the notifications here.
	public sealed class WithFacingDeathAnimation : ConditionalTrait<WithFacingDeathAnimationInfo>, INotifyKilled, INotifyCrushed
	{
		readonly RenderSprites renderSprites;
		bool crushed;

		public WithFacingDeathAnimation(Actor self, WithFacingDeathAnimationInfo info)
			: base(info)
		{
			renderSprites = self.Trait<RenderSprites>();
		}

		public static WAngle DeathFacing(IFacing facing)
		{
			return facing?.Facing ?? WAngle.Zero;
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			if (crushed || IsTraitDisabled)
				return;

			var palette = Info.DeathSequencePalette;
			if (Info.DeathPaletteIsPlayerPalette)
				palette += self.Owner.InternalName;

			if (e.Damage.DamageTypes.IsEmpty)
			{
				if (Info.FallbackSequence != null)
					SpawnDeathAnimation(self, Info.FallbackSequence, palette);

				return;
			}

			var sequence = Info.DeathSequence;
			if (Info.UseDeathTypeSuffix)
			{
				var damageType = Info.DeathTypes.Keys.FirstOrDefault(e.Damage.DamageTypes.Contains);
				if (damageType == null)
					return;

				sequence += Info.DeathTypes[damageType].Random(self.World.SharedRandom);
			}

			SpawnDeathAnimation(self, sequence, palette);
		}

		void SpawnDeathAnimation(Actor self, string sequence, string palette)
		{
			var pos = self.CenterPosition;
			var image = renderSprites.GetImage(self);
			var facing = DeathFacing(self.TraitOrDefault<IFacing>());
			self.World.AddFrameEndTask(w => w.Add(new SpriteEffect(pos, facing, w, image, sequence, palette, delay: Info.Delay)));
		}

		void INotifyCrushed.OnCrush(Actor self, Actor crusher, BitSet<CrushClass> crushClasses)
		{
			crushed = true;
			if (Info.CrushedSequence == null)
				return;

			var palette = Info.CrushedSequencePalette;
			if (Info.CrushedPaletteIsPlayerPalette)
				palette += self.Owner.InternalName;

			SpawnDeathAnimation(self, Info.CrushedSequence, palette);
		}

		void INotifyCrushed.WarnCrush(Actor self, Actor crusher, BitSet<CrushClass> crushClasses) { }
	}
}

