#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 *
 * Adapted from OpenRA.Mods.CA.Projectiles.PlasmaBeam for the Scrin Mothership
 * Catalyst Cannon: the beam is always anchored to the source actor's core
 * (its horizontal center) and ends at the true terrain height directly below
 * the actor, so it is always perfectly vertical and never stops below ground.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.GameRules;
using OpenRA.Graphics;
using OpenRA.Mods.AS.Graphics;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Projectiles
{
	[Desc("Vertical orbital beam projectile.",
		"Always fires straight down from the source actor's core (its horizontal position) to the",
		"true terrain height directly below the actor, never angled and never below the terrain.")]
	public class CatalystVerticalBeamInfo : IProjectileInfo
	{
		[Desc("The maximum duration (in ticks) of the beam's existence.")]
		public readonly int Duration = 10;

		[Desc("Color of the beam.")]
		public readonly Color[] Colors = null;

		[Desc("Inner lightness of the distortion beam. 0xff = 255")]
		public readonly byte InnerLightness = 0xff;

		[Desc("Outer lightness of the distortion beam. 0x80 = 128")]
		public readonly byte OuterLightness = 0x80;

		[Desc("The radius of the distortion beam.")]
		public readonly int Radius = 3;

		[Desc("Initial distortion offset.")]
		public readonly int Distortion = 0;

		[Desc("Distortion added per tick for duration of beam.")]
		public readonly int DistortionAnimation = 0;

		[Desc("Maximum length per segment of distortion beam.")]
		public readonly WDist SegmentLength = WDist.Zero;

		[Desc("Equivalent to sequence ZOffset. Controls Z sorting.")]
		public readonly int ZOffset = 0;

		[Desc("Beam can be blocked.")]
		public readonly bool Blockable = false;

		[Desc("Draw primary center beam.")]
		public readonly bool CenterBeam = false;

		[Desc("Draw a second center beam (for 'glow' effect).")]
		public readonly bool SecondaryCenterBeam = false;

		[Desc("The width of the zap.")]
		public readonly WDist CenterBeamWidth = new WDist(86);

		[Desc("The width of the zap.")]
		public readonly WDist SecondaryCenterBeamWidth = new WDist(86);

		[Desc("The shape of the beam. Accepts values Cylindrical or Flat.")]
		public readonly BeamRenderableShape CenterBeamShape = BeamRenderableShape.Cylindrical;

		[Desc("Color of the primary central beam.")]
		public readonly Color CenterBeamColor = Color.Red;

		[Desc("Color of the secondary central beam.")]
		public readonly Color SecondaryCenterBeamColor = Color.Red;

		[Desc("Image containing launch effect sequence.")]
		public readonly string LaunchEffectImage = null;

		[SequenceReference(nameof(LaunchEffectImage), allowNullImage: true)]
		[Desc("Launch effect sequence to play.")]
		public readonly string LaunchEffectSequence = null;

		[PaletteReference]
		[Desc("Palette to use for launch effect.")]
		public readonly string LaunchEffectPalette = "effect";

		[Desc("If true will recalculate colours every tick.")]
		public readonly bool RecalculateColors = false;

		[Desc("If greater than zero will recalculate distortions at this interval.")]
		public readonly int RecalculateDistortionInterval = 0;

		[Desc("Ticks at which to do warhead impacts.")]
		public readonly int[] ImpactTicks = { 0 };

		[Desc("If greater than zero will do warhead impacts at this interval.")]
		public readonly int ImpactInterval = 0;

		[Desc("If target direction angle changes this much then beam will shut off.")]
		public readonly WAngle MaxFacingDeviation = new WAngle(512);

		[Desc("To use the basic logic without a visual.")]
		public readonly bool Invisible = false;

		public IProjectile Create(ProjectileArgs args) { return new CatalystVerticalBeam(args, this); }
	}

	public class CatalystVerticalBeam : IProjectile, ISync
	{
		readonly CatalystVerticalBeamInfo info;
		readonly ProjectileArgs args;
		readonly MersenneTwister random;
		readonly bool hasLaunchEffect;
		readonly int numSegments;

		Color[] colors;
		int ticks = 0;
		WPos[] offsets;
		WVec[] distortions;
		WVec leftVector;
		WVec upVector;
		WAngle initialMuzzleFacing;
		bool recalculateOffsets;

		[VerifySync]
		WPos target, source, lastTarget, lastSource;

		public CatalystVerticalBeam(ProjectileArgs args, CatalystVerticalBeamInfo info)
		{
			this.args = args;
			this.info = info;

			random = args.SourceActor.World.SharedRandom;

			UpdateVerticalEndpoints();
			lastSource = source;
			lastTarget = target;

			var direction = target - source;
			initialMuzzleFacing = args.CurrentMuzzleFacing();

			numSegments = info.SegmentLength > WDist.Zero
				? Math.Max(1, (direction.Length - 1) / info.SegmentLength.Length + 1)
				: 1;
			offsets = new WPos[numSegments + 1];
			distortions = new WVec[numSegments + 1];

			// Check for blocking actors
			CheckBlocked();
			CalculateColors(direction);
			CalculateBeam(direction);
			DoImpacts();

			// Do launch effect
			hasLaunchEffect = !string.IsNullOrEmpty(info.LaunchEffectImage) && !string.IsNullOrEmpty(info.LaunchEffectSequence);
			if (hasLaunchEffect)
			{
				Func<WAngle> getMuzzleFacing = () => args.CurrentMuzzleFacing();
				args.SourceActor.World.AddFrameEndTask(w => w.Add(new SpriteEffect(args.CurrentSource, getMuzzleFacing, args.SourceActor.World,
					info.LaunchEffectImage, info.LaunchEffectSequence, info.LaunchEffectPalette)));
			}
		}

		// The beam is always anchored to the firing actor's exact horizontal center and ends at the
		// true terrain height directly below it. Snap the source XY to the actor center as well so a
		// pitched/rolled aircraft core bone can never tilt the beam.
		void UpdateVerticalEndpoints()
		{
			var actor = args.SourceActor;
			var center = actor.CenterPosition;
			var current = args.CurrentSource();
			var map = actor.World.Map;

			source = new WPos(center.X, center.Y, current.Z);
			var groundZ = center.Z - map.DistanceAboveTerrain(center).Length;
			target = new WPos(center.X, center.Y, groundZ);
		}

		void CheckBlocked()
		{
			if (info.Blockable && BlocksProjectiles.AnyBlockingActorsBetween(args.SourceActor.World, args.SourceActor.Owner, source, target, info.CenterBeamWidth, out var blockedPos))
				target = blockedPos;
		}

		void CalculateColors(WVec direction)
		{
			if (info.Invisible)
				return;

			if (ticks > 0 && !info.RecalculateColors)
				return;

			var rangeBonusAlpha = GetRangeBonusAlpha(direction);

			// Set colours for beam center to beam edge (from InnerLightness to OuterLightness)
			colors = new Color[info.Radius];
			for (var i = 0; i < info.Radius; i++)
			{
				var color = info.Colors == null ? Color.Red : info.Colors.Random(Game.CosmeticRandom);
				var bw = (float)((info.InnerLightness - info.OuterLightness) * i / (Math.Max(info.Radius - 1, 1)) + info.OuterLightness) / 0xff;
				var alpha = (float)color.A + rangeBonusAlpha;
				var dstR = bw > .5 ? 1 - (1 - 2 * (bw - .5)) * (1 - (float)color.R / 0xff) : 2 * bw * ((float)color.R / 0xff);
				var dstG = bw > .5 ? 1 - (1 - 2 * (bw - .5)) * (1 - (float)color.G / 0xff) : 2 * bw * ((float)color.G / 0xff);
				var dstB = bw > .5 ? 1 - (1 - 2 * (bw - .5)) * (1 - (float)color.B / 0xff) : 2 * bw * ((float)color.B / 0xff);
				colors[i] = Color.FromArgb((int)(alpha), (int)(dstR * 0xff), (int)(dstG * 0xff), (int)(dstB * 0xff));
			}
		}

		void CalculateDistortion(WVec direction)
		{
			if (info.Distortion == 0 && info.DistortionAnimation == 0)
				return;

			if (ticks == 0 || (info.RecalculateDistortionInterval > 0 && (ticks + 1) % info.RecalculateDistortionInterval == 0))
			{
				offsets = new WPos[numSegments + 1];
				distortions = new WVec[numSegments + 1];
				recalculateOffsets = true;

				if (ticks == 0)
				{
					leftVector = new WVec(direction.Y, -direction.X, 0);
					if (leftVector.Length != 0)
						leftVector = 1024 * leftVector / leftVector.Length;

					upVector = leftVector.Length != 0
						? new WVec(
						-direction.X * direction.Z,
						-direction.Z * direction.Y,
						direction.X * direction.X + direction.Y * direction.Y)
						: new WVec(direction.Z, direction.Z, 0);
					if (upVector.Length != 0)
						upVector = 1024 * upVector / upVector.Length;
				}
			}
		}

		void CalculateBeam(WVec direction)
		{
			if (info.Invisible)
				return;

			CalculateDistortion(direction);

			var shouldDistort = (ticks == 0 && info.Distortion != 0) || (ticks > 0 && info.DistortionAnimation != 0);

			// Always keep the beam starting at source and ending at target
			offsets[0] = source;
			offsets[offsets.Length - 1] = target;

			// For each offset between the start and end, set positions and apply any distortion
			for (var i = 1; i < numSegments; i++)
			{
				// If initialising or source/target have moved set segment base positions
				if (ticks == 0 || lastSource != source || target != lastTarget || recalculateOffsets)
				{
					var segmentStart = direction / numSegments * i;
					offsets[i] = source + segmentStart + distortions[i];
				}

				// Apply distortion to each offset.
				if (shouldDistort)
				{
					var angle = WAngle.FromDegrees(random.Next(360));
					var distortion = random.Next(ticks > 0 ? info.DistortionAnimation : info.Distortion);

					var distOffset = distortion * angle.Cos() * leftVector / (1024 * 1024)
						+ distortion * angle.Sin() * upVector / (1024 * 1024);

					offsets[i] += distOffset;
					distortions[i] += distOffset;
				}
			}

			recalculateOffsets = false;
		}

		void DoImpacts()
		{
			if (info.ImpactTicks.Contains(ticks) || (info.ImpactInterval > 0 && (ticks + 1) % info.ImpactInterval == 0))
			{
				// Do the beam impact (warheads) at the true terrain point below the actor.
				var warheadArgs = new WarheadArgs(args)
				{
					ImpactOrientation = new WRot(WAngle.Zero, OpenRA.Mods.Common.Util.GetVerticalAngle(source, target), args.CurrentMuzzleFacing()),
					ImpactPosition = target,
				};

				args.Weapon.Impact(Target.FromPos(target), warheadArgs);
			}
		}

		public void Tick(World world)
		{
			var actor = args.SourceActor;
			if (actor == null || actor.IsDead || actor.Disposed || !actor.IsInWorld)
			{
				world.AddFrameEndTask(w => w.Remove(this));
				return;
			}

			UpdateVerticalEndpoints();

			if (info.MaxFacingDeviation.Angle < 512 && !OpenRA.Mods.Common.Util.FacingWithinTolerance(args.CurrentMuzzleFacing(), initialMuzzleFacing, info.MaxFacingDeviation))
			{
				world.AddFrameEndTask(w => w.Remove(this));
				return;
			}

			var direction = target - source;

			CheckBlocked();
			CalculateColors(direction);

			if (++ticks >= info.Duration)
			{
				world.AddFrameEndTask(w => w.Remove(this));
				return;
			}

			CalculateBeam(direction);
			DoImpacts();

			lastSource = source;
			lastTarget = target;
		}

		// workaround to stop closer targets resulting in beam with lower alpha
		int GetRangeBonusAlpha(WVec direction)
		{
			var range = direction.Length;
			var alphaIncreaser = 5120 - range;
			if (alphaIncreaser > 0)
				return alphaIncreaser / 200;

			return 0;
		}

		public IEnumerable<IRenderable> Render(WorldRenderer worldRenderer)
		{
			if (info.Invisible)
				yield break;

			if (worldRenderer.World.FogObscures(target) &&
				worldRenderer.World.FogObscures(source))
				yield break;

			if (ticks < info.Duration)
			{
				var zOffset = info.ZOffset;
				var verticalDiff = target.Y - source.Y;
				if (verticalDiff > 0)
					zOffset += verticalDiff;

				if (info.CenterBeam)
				{
					var rc = Color.FromArgb((info.Duration - ticks) * info.CenterBeamColor.A / info.Duration, info.CenterBeamColor);
					yield return new BeamRenderable(source, zOffset + 2, target - source, info.CenterBeamShape, info.CenterBeamWidth, rc);

					if (info.SecondaryCenterBeam)
					{
						var src = Color.FromArgb((info.Duration - ticks) * info.SecondaryCenterBeamColor.A / info.Duration, info.SecondaryCenterBeamColor);
						yield return new BeamRenderable(source, zOffset + 1, target - source,
							info.CenterBeamShape, info.SecondaryCenterBeamWidth, src);
					}
				}

				for (var i = 0; i < offsets.Length - 1; i++)
					for (var j = 0; j < info.Radius; j++)
						yield return new KKNDLaserRenderable(offsets, zOffset, new WDist(32 + (info.Radius - j - 1) * 64), colors[j]);
			}
		}
	}
}
