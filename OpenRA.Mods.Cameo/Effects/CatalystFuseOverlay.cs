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
using System.Numerics;
using OpenRA.Effects;
using OpenRA.Graphics;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Effects
{
	sealed class CatalystFuseOverlay : IEffect, ISpatiallyPartitionable
	{
		readonly World world;
		readonly Actor target;
		readonly CatalystFuse fuse;
		readonly CatalystChainInfo info;
		readonly Animation anim;
		readonly Vector3 tint;
		readonly string palette;
		WPos pos;
		bool initialized;
		bool removed;

		public CatalystFuseOverlay(World world, Actor target, CatalystFuse fuse, CatalystChainInfo info)
		{
			this.world = world;
			this.target = target;
			this.fuse = fuse;
			this.info = info;
			palette = info.FuseOverlayPalette;
			tint = new Vector3(info.FuseOverlayTint.R, info.FuseOverlayTint.G, info.FuseOverlayTint.B) / 255f;
			anim = new Animation(world, info.FuseOverlayImage);
		}

		void IEffect.Tick(World w)
		{
			if (removed)
				return;

			if (!fuse.Active || target == null || target.IsDead || target.Disposed || !target.IsInWorld || target.OccupiesSpace == null)
			{
				removed = true;
				w.AddFrameEndTask(world2 =>
				{
					world2.Remove(this);
					if (initialized)
						world2.ScreenMap.Remove(this);
				});
				return;
			}

			pos = target.CenterPosition + info.FuseOverlayOffset;
			if (!initialized)
			{
				anim.PlayRepeating(info.FuseOverlaySequence);
				w.ScreenMap.Add(this, pos, anim.Image);
				initialized = true;
			}
			else
			{
				anim.Tick();
				w.ScreenMap.Update(this, pos, anim.Image);
			}
		}

		IEnumerable<IRenderable> IEffect.Render(WorldRenderer wr)
		{
			if (removed || !initialized || !fuse.Active || target == null || target.IsDead || target.Disposed
				|| !target.IsInWorld || target.OccupiesSpace == null || !target.CanBeViewedByPlayer(world.RenderPlayer)
				|| world.FogObscures(pos))
				return SpriteRenderable.None;

			return anim.Render(pos, wr.Palette(palette))
				.Where(r => r is IModifyableRenderable)
				.Select(r =>
				{
					var mr = (IModifyableRenderable)r;
					return mr.WithTint(tint, mr.TintModifiers);
				});
		}
	}
}
