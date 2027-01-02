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
using System.Numerics;
using OpenRA.Effects;
using OpenRA.Graphics;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Effects
{
	sealed class CatalystChargeGlow : IEffect, ISpatiallyPartitionable
	{
		const int BloomIntervalTicks = 4;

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
		int lastBloomTick = -BloomIntervalTicks;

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
				yield break;

			var sequence = anim.CurrentSequence;
			if (sequence == null)
				yield break;

			var totalTicks = info.ChargeTicks;
			var chargeLevel = attack.ChargeLevel;
			var chargeFraction = totalTicks > 0
				? Math.Clamp(chargeLevel / (float)totalTicks, 0f, 1f)
				: 1f;
			var final2s = totalTicks > 0
				? Math.Clamp((chargeLevel - (totalTicks - 50)) / 50f, 0f, 1f)
				: 1f;
			var final3s = totalTicks > 0
				? Math.Clamp((chargeLevel - (totalTicks - 75)) / 75f, 0f, 1f)
				: 1f;

			// Deterministic, charge-level-integrated pulse that speeds up smoothly over the final 2 seconds.
			var tick = world.WorldTick;
			var final2sTicks = Math.Max(0, chargeLevel - (totalTicks - 50));
			var pulsePhase = chargeLevel * 0.35f + 0.55f * final2sTicks * final2sTicks / 100f;
			var pulse = MathF.Sin(pulsePhase);
			var flicker = (tick / 3) % 2 == 0 ? 1.08f : 0.96f;

			var (sprite, rotation) = sequence.GetSpriteWithRotation(anim.CurrentFrame, WAngle.Zero);
			var paletteRef = wr.Palette(palette);
			var tintModifiers = sequence.IgnoreWorldTint ? TintModifiers.IgnoreWorldTint : TintModifiers.None;
			var frameAlpha = sequence.GetAlpha(anim.CurrentFrame);

			var hotMix = Math.Clamp(0.35f + 0.55f * final3s, 0f, 1f);

			// (c) Dynamic GlowRenderer bloom at the core lights the surrounding Mothership hull.
			// Register at most once per few ticks so overlapping fades stay smooth.
			if (Game.Settings.Graphics.LaserGlow && tick - lastBloomTick >= BloomIntervalTicks)
			{
				lastBloomTick = tick;
				var glowRenderer = world.WorldActor?.TraitOrDefault<GlowRenderer>();
				if (glowRenderer != null)
				{
					var bloomScale = (0.8f + 1.0f * chargeFraction + 0.35f * final3s) * (1f + 0.12f * final2s * pulse);
					var bloomIntensity = 0.7f + 0.6f * chargeFraction + 0.7f * final3s * final3s;
					var selfBrighten = 0.22f + 0.38f * chargeFraction + 0.5f * final3s * final3s;
					var bloomColor = Color.FromArgb(255,
						(int)(info.ChargeGlowTint.R + (150 - info.ChargeGlowTint.R) * hotMix),
						(int)(info.ChargeGlowTint.G + (255 - info.ChargeGlowTint.G) * hotMix),
						(int)(info.ChargeGlowTint.B + (240 - info.ChargeGlowTint.B) * hotMix));
					glowRenderer.RegisterGlow(pos, pos, bloomColor,
						scale: bloomScale,
						fadeFrames: 20,
						fadeInFrames: 4,
						intensity: bloomIntensity,
						selfBrighten: selfBrighten);
				}
			}

			// (a) Additive cyan-emerald plasma corona: grows from 0.8x to 1.85x of the sequence's
			// base scale with an accelerating pulse in the final 2 seconds.
			var coronaPulse = 1f + (0.04f + 0.12f * final2s) * pulse;
			var coronaScale = sequence.Scale * (0.8f + 1.05f * MathF.Pow(chargeFraction, 1.35f)) * coronaPulse;
			var coronaAlpha = Math.Clamp(
				(info.ChargeGlowMinAlpha + (1f - info.ChargeGlowMinAlpha) * chargeFraction)
				* (0.9f + 0.25f * final2s) * flicker, 0f, 1f);
			yield return new SpriteRenderable(sprite, pos, WVec.Zero, sequence.ZOffset, paletteRef,
				coronaScale, frameAlpha * coronaAlpha, tint, tintModifiers, false, rotation);

			// (b1) Hot white-cyan inner core, sharpening sharply over the final 3 seconds.
			var coreTint = Vector3.Lerp(tint, Vector3.One, hotMix);
			var coreScale = sequence.Scale * (0.28f + 0.24f * chargeFraction + 0.10f * final3s)
				* (1f + 0.10f * final2s * pulse);
			var coreAlpha = Math.Clamp(
				(0.22f + 0.38f * chargeFraction + 0.65f * final3s * final3s) * frameAlpha, 0f, 1f);
			yield return new SpriteRenderable(sprite, pos, WVec.Zero, sequence.ZOffset + 1, paletteRef,
				coreScale, coreAlpha, coreTint, tintModifiers, false, rotation);

			// (b2) Horizontal anamorphic lens flare built from the engine's additive LensFlareRenderable
			// (wide horizontal rays, short vertical rays, hot core ellipse), intensifying in the final 3 seconds.
			var flareBoost = 1f + (0.10f + 0.22f * final2s) * pulse;
			var flarePower = Math.Clamp(
				(0.16f + 0.30f * chargeFraction + 0.72f * final3s * final3s) * flareBoost, 0f, 1f);
			var flareRayColor = Color.FromArgb(
				(int)(235f * flarePower),
				(int)(info.ChargeGlowTint.R + (170 - info.ChargeGlowTint.R) * hotMix),
				(int)(info.ChargeGlowTint.G + (252 - info.ChargeGlowTint.G) * hotMix),
				(int)(info.ChargeGlowTint.B + (255 - info.ChargeGlowTint.B) * hotMix));
			var flareCoreColor = Color.FromArgb(
				(int)(255f * Math.Clamp(flarePower * 1.15f, 0f, 1f)),
				(int)(210 + 45 * hotMix),
				255,
				255);
			var horizontalLength = (70f + 160f * chargeFraction + 150f * final3s)
				* (1f + 0.08f * final2s * pulse);
			var verticalLength = 8f + 10f * chargeFraction + 8f * final3s;
			var rayWidth = 1.2f + 2.2f * chargeFraction + 1.4f * final3s;
			var flareCoreSize = 4f + 8f * chargeFraction + 8f * final3s;
			yield return new LensFlareRenderable(pos, sequence.ZOffset + 2, flareRayColor, flareCoreColor,
				horizontalLength, verticalLength, rayWidth, flareCoreSize);
		}
	}
}
