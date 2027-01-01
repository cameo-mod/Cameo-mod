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
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using OpenRA.Effects;
using OpenRA.Graphics;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Effects
{
	sealed class CatalystChargeGlow : IEffect, ISpatiallyPartitionable
	{
		readonly World world;
		readonly Actor actor;
		readonly AttackAircraftCharged attack;
		readonly AttackAircraftChargedInfo info;
		readonly int serial;
		readonly Animation anim;
		readonly Vector3 tint;
		readonly string palette;
		WPos pos;
		bool initialized;
		bool removed;

		public CatalystChargeGlow(World world, Actor actor, AttackAircraftCharged attack, AttackAircraftChargedInfo info, int serial)
		{
			this.world = world;
			this.actor = actor;
			this.attack = attack;
			this.info = info;
			this.serial = serial;
			palette = info.ChargeGlowPalette;
			tint = new Vector3(info.ChargeGlowTint.R, info.ChargeGlowTint.G, info.ChargeGlowTint.B) / 255f;
			anim = new Animation(world, info.ChargeGlowImage);
		}

		void IEffect.Tick(World w)
		{
			if (removed)
				return;

			if (actor == null || actor.IsDead || actor.Disposed || !actor.IsInWorld
				|| !attack.IsCharging || attack.ChargeSerial != serial)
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

			pos = actor.CenterPosition + info.ChargeGlowOffset;
			if (!initialized)
			{
				anim.PlayRepeating(info.ChargeGlowSequence);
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
			if (removed || !initialized || actor == null || actor.IsDead || actor.Disposed || !actor.IsInWorld
				|| !attack.IsCharging || attack.ChargeSerial != serial
				|| world.FogObscures(actor) || world.FogObscures(pos))
				return SpriteRenderable.None;

			var chargeFraction = info.ChargeTicks > 0
				? Math.Clamp(attack.ChargeLevel / (float)info.ChargeTicks, 0f, 1f)
				: 1f;
			var alpha = info.ChargeGlowMinAlpha + (1f - info.ChargeGlowMinAlpha) * chargeFraction;
			if ((world.WorldTick / 3) % 2 == 0)
				alpha = Math.Min(1f, alpha * 1.15f);

			return anim.Render(pos, wr.Palette(palette))
				.Where(r => r is IModifyableRenderable)
				.Select(r =>
				{
					var mr = (IModifyableRenderable)r;
					return mr.WithAlpha(mr.Alpha * alpha).WithTint(tint, mr.TintModifiers);
				});
		}
	}
}
