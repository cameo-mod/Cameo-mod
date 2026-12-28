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

/*
 * Retail GLAVehicleCombatBike has a RiderChangeContain (GLAVehicle.ini 1342-1370): seven GLA infantry may ride (Rider1-7: Worker, Rebel,
 * Tunnel Defender, Jarmen Kell, Terrorist, Hijacker, Saboteur); a new rider evacuates the old one; the rider's veterancy passes to the cycle
 * and back (RiderChangeContain.cpp onContaining, onRemoving); a cycle whose rider gets off is scuttled, tips over and is removed after
 * ScuttleDelay = 1500 ms without an explosion or a wreck. Ours is a one-soldier transport whose passenger fires from it (AttackGarrisoned);
 * this adds those four rules.
 *
 * The engine's Cargo cannot say who may ride, and pushing a rider off to make room would also push him off for a soldier who may not ride.
 * So the cycle's Cargo has room for two, and this trait puts one of the two off at once: the newcomer if he may not ride, the old rider if he may.
 */

using System.Collections.Frozen;
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	public static class GeneralsRiderRules
	{
		/// <summary>Who of the two on board gets off: the newcomer when he may not ride, else the rider who was there (null when nobody has to).</summary>
		public static int? GetsOff(bool newcomerMayRide, int aboard)
		{
			if (!newcomerMayRide)
				return 1;
			return aboard > 1 ? 0 : null;
		}
	}

	[Desc("A motorcycle's rider as in retail: only the listed actors ride, a new rider puts the old one off, veterancy passes between rider and cycle,",
		"and a cycle whose rider gets off tips over and is gone after ToppleDelay. The cycle's Cargo needs MaxWeight 2.")]
	public class GeneralsRiderChangeInfo : TraitInfo, Requires<CargoInfo>
	{
		[ActorReference]
		[Desc("Actors that may ride.")]
		public readonly FrozenSet<string> Riders = FrozenSet<string>.Empty;

		[Desc("Ticks from the rider getting off to the cycle being gone (retail ScuttleDelay 1500 ms).")]
		public readonly int ToppleDelay = 45;

		[GrantedConditionReference]
		[Desc("Condition while the cycle is tipping over: pause its Cargo with it, so nobody boards a falling cycle.")]
		public readonly string ToppledCondition = null;

		public override object Create(ActorInitializer init) { return new GeneralsRiderChange(this); }
	}

	public class GeneralsRiderChange : INotifyPassengerEntered, INotifyPassengerExited, ITick
	{
		readonly GeneralsRiderChangeInfo info;
		readonly System.Func<Actor, bool> isRider;
		int topple = -1;
		int token = Actor.InvalidConditionToken;

		public GeneralsRiderChange(GeneralsRiderChangeInfo info)
		{
			this.info = info;
			isRider = p => info.Riders.Contains(p.Info.Name);
		}

		void INotifyPassengerEntered.OnPassengerEntered(Actor self, Actor passenger)
		{
			var mayRide = info.Riders.Contains(passenger.Info.Name);
			if (mayRide)
				Share(passenger, self);

			// after this tick's own entering is done, so that nobody is moved while the engine is still loading him
			self.World.AddFrameEndTask(w =>
			{
				if (self.IsDead || !self.IsInWorld)
					return;

				var aboard = self.Trait<Cargo>().Passengers.ToArray();
				var off = GeneralsRiderRules.GetsOff(mayRide, aboard.Length);
				if (off == null)
					return;

				var leaving = mayRide ? aboard.FirstOrDefault(p => p != passenger) : passenger;
				if (leaving != null)
					PutOff(self, leaving);
			});
		}

		void INotifyPassengerExited.OnPassengerExited(Actor self, Actor passenger)
		{
			// a destroyed cycle takes its rider with it; a soldier who never had a seat changes nothing
			if (self.IsDead || !info.Riders.Contains(passenger.Info.Name))
				return;

			Share(self, passenger);
			topple = info.ToppleDelay;
		}

		void ITick.Tick(Actor self)
		{
			if (topple < 0)
				return;

			// somebody else is already in the saddle
			if (self.Trait<Cargo>().Passengers.Any(isRider))
			{
				topple = -1;
				if (token != Actor.InvalidConditionToken)
					token = self.RevokeCondition(token);
				return;
			}

			if (token == Actor.InvalidConditionToken && !string.IsNullOrEmpty(info.ToppledCondition))
				token = self.GrantCondition(info.ToppledCondition);

			// retail: no explosion and no wreck, the fallen cycle is simply gone
			if (--topple <= 0)
				self.Dispose();
		}

		static void Share(Actor from, Actor to)
		{
			var has = from.TraitOrDefault<GainsExperience>();
			var gets = to.TraitOrDefault<GainsExperience>();
			if (has != null && gets != null && has.Level > gets.Level)
				gets.GiveLevels(has.Level - gets.Level, true);
		}

		static void PutOff(Actor self, Actor passenger)
		{
			var cargo = self.Trait<Cargo>();
			if (!cargo.Passengers.Contains(passenger))
				return;

			cargo.Unload(self, passenger);
			var positionable = passenger.Trait<IPositionable>();
			var cell = self.World.Map.FindTilesInCircle(self.Location, 2)
				.Where(c => c != self.Location && positionable.CanEnterCell(c, self, BlockedByActor.All))
				.DefaultIfEmpty(self.Location)
				.First();
			positionable.SetPosition(passenger, cell);
			self.World.Add(passenger);
		}
	}
}
