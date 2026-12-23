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
using System.Linq;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("The Particle Uplink Cannon beam's own sweep. Stock ParticleUplinkCannonUpdate.cpp 454-480 (automatic mode): the beam position runs an S curve from",
		"-0.5 x SwathOfDeathDistance to +0.5 x SwathOfDeathDistance along the line from the firing building to the target (x, linear in time) with y = sin(2 PI f - PI) x SwathOfDeathAmplitude,",
		"over the whole firing time. FactionBuilding.ini: SwathOfDeathDistance 200, SwathOfDeathAmplitude 50, TotalFiringTime 10000 ms. At the project scale (34.13 world units a stock unit)",
		"that is Distance 6826 and Amplitude 1707 over 300 ticks. The curve is centred on the cell the beam was spawned on. The first tick of the actor fixes the centre and the direction (from the owner's",
		"nearest HostTypes building to the beam; +x when there is none). Once the actor has a Fly activity (the player ordered it to move: stock's manual targeting mode) the sweep stops and the player drives it.",
		"An actor can carry several instances (ParticleBeamSweep@a, ParticleBeamSweep@b), each with its own RequiresCondition, Distance and Duration, so a beam variant with a longer life gets its own sweep length.")]
	public class ParticleBeamSweepInfo : ConditionalTraitInfo
	{
		[Desc("Length of the sweep along the building-to-target line, in world units (stock 200 x 34.13).")]
		public readonly int Distance = 6826;

		[Desc("Height of the sine across that line, in world units (stock 50 x 34.13).")]
		public readonly int Amplitude = 1707;

		[Desc("Ticks of one sweep (stock TotalFiringTime 10000 ms = 300 ticks).")]
		public readonly int Duration = 300;

		[Desc("Actor types of the firing building; the sweep direction runs from the owner's nearest one to the beam.")]
		public readonly string[] HostTypes = { "usa_particlecannon" };

		public override object Create(ActorInitializer init) { return new ParticleBeamSweep(this); }
	}

	public class ParticleBeamSweep : ConditionalTrait<ParticleBeamSweepInfo>, ITick
	{
		const int DirectionScale = 65536;

		WPos centre;
		int dirX = DirectionScale;
		int dirY;
		int ticks = -1;
		bool manual;

		public ParticleBeamSweep(ParticleBeamSweepInfo info)
			: base(info)
		{
		}

		// The beam is put at the START of the path when the trait is enabled, which is when the actor is created and before it is in the world,
		// so the first drawn frame and the first PeriodicExplosion pulse are at the start. Doing it on the first Tick left pulse 1 at the aim point and made the beam jump 3.4 cells one tick later.
		protected override void TraitEnabled(Actor self)
		{
			Begin(self);
		}

		void Begin(Actor self)
		{
			if (ticks >= 0)
				return;

			centre = self.CenterPosition;
			var host = self.World.Actors
				.Where(a => !a.IsDead && a.IsInWorld && a.Owner == self.Owner && Info.HostTypes.Contains(a.Info.Name))
				.OrderBy(a => (a.CenterPosition - centre).HorizontalLengthSquared)
				.FirstOrDefault();
			if (host != null)
				(dirX, dirY) = Direction(centre.X - host.CenterPosition.X, centre.Y - host.CenterPosition.Y);

			ticks = 0;
			Place(self);
		}

		// The beam damages where it stands, so its path is computed in integers: floating point can round differently on another operating system.
		static long RoundDivide(long value, long by)
		{
			return value >= 0 ? (value + by / 2) / by : -((-value + by / 2) / by);
		}

		/// <summary>The unit vector along (vx, vy) times 65536; +x when both are zero.</summary>
		public static (int X, int Y) Direction(int vx, int vy)
		{
			var lengthSquared = (long)vx * vx + (long)vy * vy;
			if (lengthSquared == 0)
				return (DirectionScale, 0);

			// the length in 1/256 world units
			var length = Exts.ISqrt(lengthSquared * 65536);
			return ((int)RoundDivide((long)vx * DirectionScale * 256, length), (int)RoundDivide((long)vy * DirectionScale * 256, length));
		}

		/// <summary>Where the beam is after this many ticks, from the centre of the sweep.</summary>
		public static (int X, int Y) SweepOffset(int ticks, int duration, int distance, int amplitude, int dirX, int dirY)
		{
			var whole = Math.Max(1, duration);

			// sin(2 PI f - PI) on the engine's circle of 1024 steps, between two entries of its table, times 1024 * whole
			var step = (long)ticks * 1024;
			var index = (int)(step / whole);
			var rest = step % whole;
			var sine = new WAngle(index - 512).Sin() * (whole - rest) + new WAngle(index - 511).Sin() * rest;

			// along and across the line in 1/256 world units
			var along = (long)distance * 256 * ticks / whole - (long)distance * 128;
			var across = (long)amplitude * 256 * sine / (1024L * whole);
			const long Scale = 256L * DirectionScale;
			return ((int)RoundDivide(along * dirX - across * dirY, Scale), (int)RoundDivide(along * dirY + across * dirX, Scale));
		}

		void Place(Actor self)
		{
			var offset = SweepOffset(ticks, Info.Duration, Info.Distance, Info.Amplitude, dirX, dirY);
			var pos = new WPos(centre.X + offset.X, centre.Y + offset.Y, self.CenterPosition.Z);
			if (self.World.Map.Contains(self.World.Map.CellContaining(pos)))
				self.Trait<IPositionable>().SetCenterPosition(self, pos);
		}

		void ITick.Tick(Actor self)
		{
			if (IsTraitDisabled || manual || !self.IsInWorld)
				return;

			if (ticks < 0)
				Begin(self);

			// A player Move order on the beam (a Fly activity) is stock's manual targeting: the sweep ends and the order is left alone.
			// Other activities, such as an automatic attack on something in range, do not end it.
			if (self.CurrentActivity is Fly)
			{
				manual = true;
				return;
			}

			if (ticks > Info.Duration)
				return;

			Place(self);
			ticks++;
		}
	}
}
