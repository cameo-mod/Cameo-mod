#region Copyright & License Information
/*
 * Generals content pack module (Generals Update project).
 */
#endregion

using System;
using System.Linq;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("The Particle Uplink Cannon beam's own sweep (2026-12-04). Stock ParticleUplinkCannonUpdate.cpp 454-480 (automatic mode): the beam position runs an S curve from",
		"-0.5 x SwathOfDeathDistance to +0.5 x SwathOfDeathDistance along the line from the firing building to the target (x, linear in time) with y = sin(2 PI f - PI) x SwathOfDeathAmplitude,",
		"over the whole firing time. FactionBuilding.ini: SwathOfDeathDistance 200, SwathOfDeathAmplitude 50, TotalFiringTime 10000 ms. At the project scale (34.13 world units a stock unit)",
		"that is Distance 6826 and Amplitude 1707 over 300 ticks. The curve is centred on the cell the beam was spawned on. The first tick of the actor fixes the centre and the direction (from the owner's",
		"nearest HostTypes building to the beam; +x when there is none). Once the actor has a Fly activity (the player ordered it to move: stock's manual targeting mode) the sweep stops and the player drives it.",
		"Conditional (2026-12-04): an actor can carry several instances (ParticleBeamSweep@a, ParticleBeamSweep@b), each with its own RequiresCondition, Distance and Duration, so a beam variant with a longer life gets its own sweep length.")]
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
		WPos centre;
		double dirX = 1;
		double dirY;
		int ticks = -1;
		bool manual;

		public ParticleBeamSweep(ParticleBeamSweepInfo info)
			: base(info)
		{
		}

		// 2026-12-04 (lead, after the first scratch round trip): the beam is put at the START of the path when the trait is enabled, which is when the actor is created and before it is in the world,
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
			{
				double vx = centre.X - host.CenterPosition.X, vy = centre.Y - host.CenterPosition.Y;
				var len = Math.Sqrt(vx * vx + vy * vy);
				if (len > 0)
				{
					dirX = vx / len;
					dirY = vy / len;
				}
			}

			ticks = 0;
			Place(self);
		}

		void Place(Actor self)
		{
			var f = (double)ticks / Info.Duration;
			var along = f * Info.Distance - Info.Distance * 0.5;
			var across = Math.Sin(f * 2 * Math.PI - Math.PI) * Info.Amplitude;
			var x = centre.X + (int)Math.Round(along * dirX - across * dirY);
			var y = centre.Y + (int)Math.Round(along * dirY + across * dirX);
			var pos = new WPos(x, y, self.CenterPosition.Z);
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
