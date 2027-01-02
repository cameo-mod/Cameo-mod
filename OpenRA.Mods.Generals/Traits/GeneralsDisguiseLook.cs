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
using OpenRA.Graphics;
using OpenRA.Mods.Cameo.Graphics;
using OpenRA.Mods.Cnc.Traits;
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Radar;
using OpenRA.Primitives;
using OpenRA.Traits;

// What an enemy gets from a disguised Bomb Truck besides the picture: the name under the mouse, the mouse area, the selection box
// and the health bar are all the copy's (original: InGameUI.cpp 2325-2350; the copy replaces the drawable, so its geometry too).
namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Tooltip of a Bomb Truck: players fooled by the disguise read the copy's name and owner, the owner and allies read the truck's.")]
	public sealed class GeneralsDisguiseTooltipInfo : TooltipInfo, Requires<GeneralsDisguiseInfo>
	{
		public override object Create(ActorInitializer init) { return new GeneralsDisguiseTooltip(init.Self, this); }
	}

	public sealed class GeneralsDisguiseTooltip : ConditionalTrait<GeneralsDisguiseTooltipInfo>, ITooltip
	{
		readonly Actor self;

		public GeneralsDisguiseTooltip(Actor self, GeneralsDisguiseTooltipInfo info)
			: base(info)
		{
			this.self = self;
		}

		bool Fooled => !self.Disposed && self.Trait<GeneralsDisguise>().ViewerIsFooled(self);

		public ITooltipInfo TooltipInfo => Fooled ? self.Trait<Disguise>().AsTooltipInfo ?? Info : Info;

		public Player Owner => Fooled ? self.Trait<Disguise>().AsPlayer : self.Owner;
	}

	[Desc("Selectable whose mouse area is the copied vehicle's while the truck is disguised.")]
	public sealed class GeneralsDisguisedSelectableInfo : SelectableInfo, Requires<GeneralsDisguiseInfo>
	{
		public override object Create(ActorInitializer init) { return new GeneralsDisguisedSelectable(init.Self, this); }
	}

	public sealed class GeneralsDisguisedSelectable : Selectable, IMouseBounds
	{
		readonly SelectableInfo info;
		IMouseBounds own;

		public GeneralsDisguisedSelectable(Actor self, GeneralsDisguisedSelectableInfo info)
			: base(self, info)
		{
			this.info = info;
		}

		Polygon IMouseBounds.MouseoverBounds(Actor self, WorldRenderer wr)
		{
			// The screen is brought up to date after the tick: a truck that moved and died in one tick is still on its list, and a
			// destroyed actor throws on any trait lookup.
			if (self.Disposed)
				return Polygon.Empty;

			if (self.Trait<GeneralsDisguise>().TryCopyBounds(self, wr, false, out var copy))
				return copy;

			// The engine's own answer is not virtual, so a plain Interactable with the same settings gives it.
			if (own == null)
			{
				var plain = new Interactable(info);
				((INotifyCreated)plain).Created(self);
				own = plain;
			}

			return own.MouseoverBounds(self, wr);
		}
	}

	[Desc("A radar dot in the owner's colour for the owner and allies; the engine colours a disguised actor like its copy for everybody.")]
	public sealed class GeneralsDisguisedRadarInfo : AppearsOnRadarInfo, Requires<GeneralsDisguiseInfo>
	{
		public override object Create(ActorInitializer init) { return new GeneralsDisguisedRadar(this); }
	}

	// A colour modifier on the disguise trait is not enough: the dot asks the first modifier only, and a cloak trait can be that one.
	public sealed class GeneralsDisguisedRadar : AppearsOnRadar, IRadarSignature
	{
		public GeneralsDisguisedRadar(GeneralsDisguisedRadarInfo info)
			: base(info) { }

		void IRadarSignature.PopulateRadarSignatureCells(Actor self, List<(CPos Cell, Color Color)> destinationBuffer)
		{
			var first = destinationBuffer.Count;
			PopulateRadarSignatureCells(self, destinationBuffer);
			if (self.Disposed)
				return;

			var disguise = self.Trait<Disguise>();
			if (!disguise.Disguised || self.Trait<GeneralsDisguise>().ViewerIsFooled(self))
				return;

			for (var i = first; i < destinationBuffer.Count; i++)
				if (destinationBuffer[i].Color == disguise.AsPlayer.Color)
					destinationBuffer[i] = (destinationBuffer[i].Cell, self.Owner.Color);
		}
	}

	[Desc("Selection box, bars and pips that take the copied vehicle's size while the truck is disguised.")]
	public sealed class GeneralsDisguisedSelectionDecorationsInfo : OpenRA.Mods.Cameo.Traits.Render.SelectionDecorationsInfo
	{
		public override object Create(ActorInitializer init) { return new GeneralsDisguisedSelectionDecorations(init.Self, this); }
	}

	public sealed class GeneralsDisguisedSelectionDecorations : OpenRA.Mods.Cameo.Traits.Render.SelectionDecorations, IRender
	{
		readonly GeneralsDisguisedSelectionDecorationsInfo info;
		readonly Interactable interactable;

		public GeneralsDisguisedSelectionDecorations(Actor self, GeneralsDisguisedSelectionDecorationsInfo info)
			: base(self, info)
		{
			this.info = info;
			interactable = self.Trait<Interactable>();
		}

		Rectangle Box(Actor self, WorldRenderer wr)
		{
			if (self.Disposed)
				return Rectangle.Empty;

			return self.Trait<GeneralsDisguise>().TryCopyBounds(self, wr, true, out var copy) ? copy.BoundingRect : interactable.DecorationBounds(self, wr);
		}

		protected override int2 GetDecorationOrigin(Actor self, WorldRenderer wr, string pos, int2 margin)
		{
			var box = Box(self, wr);
			var (at, shift) = pos switch
			{
				"TopLeft" => (box.TopLeft, margin),
				"TopRight" => (box.TopRight, new int2(-margin.X, margin.Y)),
				"BottomLeft" => (box.BottomLeft, new int2(margin.X, -margin.Y)),
				"BottomRight" => (box.BottomRight, -margin),
				"Top" => (new int2(box.Left + box.Size.Width / 2, box.Top), new int2(0, margin.Y)),
				_ => (box.TopLeft + new int2(box.Size.Width / 2, box.Size.Height / 2), int2.Zero)
			};

			return wr.Viewport.WorldToViewPx(at) + shift;
		}

		protected override IEnumerable<IRenderable> RenderSelectionBox(Actor self, WorldRenderer wr, Color color)
		{
			yield return new SelectionBoxAnnotationRenderable(self, Box(self, wr), color);
		}

		protected override IEnumerable<IRenderable> RenderSelectionBars(Actor self, WorldRenderer wr, bool displayHealth, bool displayExtra)
		{
			if (!displayHealth && !displayExtra)
				yield break;

			if (info.LayerBarOrder)
				yield return new LayeredSelectionBarsRenderable(self, Box(self, wr), displayHealth, displayExtra);
			else
				yield return new SelectionBarsAnnotationRenderable(self, Box(self, wr), displayHealth, displayExtra);
		}

		IEnumerable<IRenderable> IRender.Render(Actor self, WorldRenderer wr)
		{
			yield break;
		}

		IEnumerable<Rectangle> IRender.ScreenBounds(Actor self, WorldRenderer wr)
		{
			yield return Box(self, wr);
		}
	}
}
