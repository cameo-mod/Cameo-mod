#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("One-mask helicopter shadow (2026-12-01; scope roster/data/a108/one-mask-shadow-scope.md). Stock Generals draws a helicopter's shadow as one",
		"stencil volume (body, rotor disc and blades at ONE darkness, W3DVolumetricShadow.cpp); WithShadow draws one copy per sprite layer, which stack.",
		"This trait draws a single baked silhouette sequence (body + disc + blades, rendered from the stock model per facing) at the ground point below the",
		"actor, tinted to ShadowColor, as a decoration (tint overlays and the target flash leave it alone). A cloaked actor's shadow follows its Cloak:",
		"hidden from viewers that cannot see the actor, and drawn at the cloak's alpha for viewers that can. Use it instead of WithShadow (-WithShadow).")]
	public class WithGroundShadowInfo : ConditionalTraitInfo, Requires<RenderSpritesInfo>, Requires<BodyOrientationInfo>
	{
		[Desc("Image of the silhouette sequence; default: the actor's image.")]
		public readonly string Image = null;

		[SequenceReference(nameof(Image), allowNullImage: true)]
		[Desc("The silhouette sequence (one frame per facing).")]
		public readonly string Sequence = "shadow";

		[PaletteReference(nameof(IsPlayerPalette))]
		public readonly string Palette = "generals";

		public readonly bool IsPlayerPalette = true;

		[Desc("Shadow colour and darkness (WithShadow's default).")]
		public readonly Color ShadowColor = Color.FromArgb(140, 0, 0, 0);

		[Desc("Offset from the ground point below the actor (the Generals planes' WithShadow Offset).")]
		public readonly WVec Offset = new(43, 128, 0);

		[Desc("Z offset against the actor's own sort position (WithShadow's -129 cancels the Offset's 128 down the screen).")]
		public readonly int ZOffset = -129;

		public override object Create(ActorInitializer init) { return new WithGroundShadow(init.Self, this); }
	}

	public class WithGroundShadow : ConditionalTrait<WithGroundShadowInfo>, IRender, ITick
	{
		readonly Animation anim;
		readonly Vector3 shadowColor;
		readonly float shadowAlpha;
		readonly Cloak[] cloaks;
		readonly string palette;

		public WithGroundShadow(Actor self, WithGroundShadowInfo info)
			: base(info)
		{
			var rs = self.Trait<RenderSprites>();
			var body = self.Trait<BodyOrientation>();
			var facing = self.TraitOrDefault<IFacing>();
			anim = new Animation(self.World, info.Image ?? rs.GetImage(self),
				facing == null ? () => WAngle.Zero : () => body.QuantizeFacing(facing.Facing)) { IsDecoration = true };
			anim.PlayRepeating(info.Sequence);
			shadowColor = new Vector3(info.ShadowColor.R, info.ShadowColor.G, info.ShadowColor.B) / 255f;
			shadowAlpha = info.ShadowColor.A / 255f;
			cloaks = self.TraitsImplementing<Cloak>().ToArray();
			palette = info.IsPlayerPalette ? info.Palette + self.Owner.InternalName : info.Palette;
		}

		// 1 = full shadow, 0 = none: a cloaked actor's shadow is what its Cloak shows the render player (Cloak.cs ModifyRender: nothing for a viewer that
		// cannot see it, the cloaked alpha for one that can).
		float CloakFactor(Actor self)
		{
			foreach (var c in cloaks)
			{
				if (!c.Cloaked)
					continue;

				if (!c.IsVisible(self, self.World.RenderPlayer))
					return 0f;

				return c.Info.CloakStyle == CloakStyle.Alpha ? (c.Info.MinCloakedAlpha + c.Info.MaxCloakedAlpha) / 2f : 1f;
			}

			return 1f;
		}

		WPos GroundPoint(Actor self, out int height)
		{
			height = self.World.Map.DistanceAboveTerrain(self.CenterPosition).Length;
			return self.CenterPosition + Info.Offset - new WVec(0, 0, height);
		}

		IEnumerable<IRenderable> IRender.Render(Actor self, WorldRenderer wr)
		{
			if (IsTraitDisabled || anim.CurrentSequence == null)
				yield break;

			var k = CloakFactor(self);
			if (k <= 0f)
				yield break;

			var pos = GroundPoint(self, out var height);
			foreach (var r in anim.Render(pos, WVec.Zero, height + Info.ZOffset, wr.Palette(palette)))
			{
				if (r is IModifyableRenderable mr)
					yield return mr.WithTint(shadowColor, mr.TintModifiers | TintModifiers.ReplaceColor).WithAlpha(shadowAlpha * k).AsDecoration();
			}
		}

		IEnumerable<Rectangle> IRender.ScreenBounds(Actor self, WorldRenderer wr)
		{
			if (IsTraitDisabled || anim.CurrentSequence == null)
				yield break;

			yield return anim.ScreenBounds(wr, GroundPoint(self, out _), WVec.Zero);
		}

		void ITick.Tick(Actor self)
		{
			anim.Tick();
		}
	}
}
