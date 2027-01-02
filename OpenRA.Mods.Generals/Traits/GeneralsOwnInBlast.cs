#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System.Linq;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	/// <summary>How long a unit has been waiting at its target, which needs no game world, so it can be tested.</summary>
	public sealed class GeneralsWaitCount
	{
		public int Ticks { get; private set; }

		/// <summary>True on the tick the limit is reached; the count then starts over. Any tick without waiting starts it over too.</summary>
		public bool Tick(bool waiting, int limit)
		{
			if (!waiting || limit <= 0)
			{
				Ticks = 0;
				return false;
			}

			if (++Ticks < limit)
				return false;

			Ticks = 0;
			return true;
		}

		public void Reset() { Ticks = 0; }

		/// <summary>Still waiting at the same place: held back, not driven off from where it began, and aiming there lately. A repeated order
		/// stops the aiming for a moment only, so a short break does not count as leaving.</summary>
		public static bool StillWaiting(bool held, long distanceSquared, long drift, int ticksNotAiming, int grace)
		{
			return held && distanceSquared <= drift * drift && ticksNotAiming <= grace;
		}

		/// <summary>An order that would take the unit back to the spot it gave up, while its own side still stands there.</summary>
		public static bool CallsBack(int ticksRemembered, long distanceSquared, long away, bool ownStillThere)
		{
			return ticksRemembered > 0 && distanceSquared <= away * away && ownStillThere;
		}
	}

	[Desc("Grants a condition while the actor's own side stands where its blast would hurt: own and allied ground units and",
		"buildings within ClearRadius, measured to the hit shape as a damage warhead measures it. The actor itself, aircraft in",
		"the air and wrecks do not count. A computer player's Bomb Truck does not set itself off while this holds, and after",
		"WaitTicks of waiting at its target it turns to another one. For that long an order back to the spot it gave up, while",
		"its own side still stands there, does not undo the new choice. Only the computer player's trucks have this trait active.")]
	public sealed class GeneralsOwnInBlastInfo : ConditionalTraitInfo
	{
		[FieldLoader.Require]
		[GrantedConditionReference]
		[Desc("Condition granted while one of its own side is in the radius.")]
		public readonly string Condition = null;

		[Desc("The outer radius of the blast.")]
		public readonly WDist ClearRadius = new(2218);

		[Desc("Target types the blast hurts.")]
		public readonly BitSet<TargetableType> ValidTargets = new("Ground", "Water");

		[Desc("Target types left out even when they match ValidTargets.")]
		public readonly BitSet<TargetableType> InvalidTargets = new("Husk");

		[Desc("Ticks of waiting at a target, held back by its own side, before the actor turns to another one. 0 to wait forever.")]
		public readonly int WaitTicks = 250;

		[Desc("The other target is further than this from where the actor waited, and an order nearer than this to that spot leads back to it.")]
		public readonly WDist AwayDistance = WDist.FromCells(4);

		[Desc("Moving further than this from where the waiting began is driving off.")]
		public readonly WDist DriftDistance = WDist.FromCells(2);

		[Desc("Ticks the actor may stop aiming without the waiting starting over (a repeated order breaks the aim for a moment).")]
		public readonly int AimGraceTicks = 25;

		[Desc("Target types never taken as the other target.")]
		public readonly BitSet<TargetableType> IgnoredTargets = new("NoAutoTarget", "Husk");

		public override object Create(ActorInitializer init) { return new GeneralsOwnInBlast(this); }

		public bool Counts(PlayerRelationship owner, BitSet<TargetableType> types, int distance)
		{
			return owner == PlayerRelationship.Ally && distance <= ClearRadius.Length
				&& ValidTargets.Overlaps(types) && !InvalidTargets.Overlaps(types);
		}
	}

	// Part of the game itself and the same on every player's computer: nothing here asks who is watching, draws a random number or
	// goes through the computer player's order queue (so a squad's hold on the truck does not stand in its way).
	public sealed class GeneralsOwnInBlast : ConditionalTrait<GeneralsOwnInBlastInfo>, ITick, IResolveOrder, INotifyOwnerChanged, ISync
	{
		readonly GeneralsWaitCount wait = new();
		int token = Actor.InvalidConditionToken;
		int notAiming;
		bool calledBack;

		[VerifySync]
		Actor chosen;

		[VerifySync]
		WPos waitingAt;

		[VerifySync]
		WPos gaveUpAt;

		[VerifySync]
		int remembered;

		[VerifySync]
		int Waited => wait.Ticks;

		/// <summary>How often the unit gave up a spot, and how often an order leading back there was answered with the new choice.</summary>
		public int GaveUp { get; private set; }
		public int CalledBack { get; private set; }

		public GeneralsOwnInBlast(GeneralsOwnInBlastInfo info)
			: base(info) { }

		void Forget()
		{
			wait.Reset();
			remembered = 0;
			calledBack = false;
			chosen = null;
		}

		protected override void TraitDisabled(Actor self)
		{
			Forget();
			if (token != Actor.InvalidConditionToken)
				token = self.RevokeCondition(token);
		}

		// A truck that changes hands starts afresh: a person's order counts at once.
		void INotifyOwnerChanged.OnOwnerChanged(Actor self, Player oldOwner, Player newOwner) { Forget(); }

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (IsTraitDisabled || remembered <= 0 || order.Target.Type == TargetType.Invalid)
				return;

			// A building is as near as its nearest targetable point.
			var near = order.Target.Positions.Select(p => (p - gaveUpAt).HorizontalLengthSquared).DefaultIfEmpty(long.MaxValue).Min();
			var away = (long)Info.AwayDistance.Length;
			calledBack = GeneralsWaitCount.CallsBack(remembered, near, away, near <= away * away && OwnInBlast(self, gaveUpAt));
		}

		void ITick.Tick(Actor self)
		{
			if (IsTraitDisabled || !self.IsInWorld)
				return;

			var held = OwnInBlast(self, self.CenterPosition);
			if (held && token == Actor.InvalidConditionToken)
				token = self.GrantCondition(Info.Condition);
			else if (!held && token != Actor.InvalidConditionToken)
				token = self.RevokeCondition(token);

			if (remembered > 0)
				remembered--;

			if (calledBack)
			{
				calledBack = false;
				CalledBack++;
				Go(self);
				return;
			}

			// The waiting starts where the truck is at its target (its attack is aiming) and held back.
			var aiming = self.TraitsImplementing<AttackBase>().Any(a => a.IsAiming);
			bool waiting;
			if (wait.Ticks == 0)
			{
				waiting = held && aiming;
				waitingAt = self.CenterPosition;
				notAiming = 0;
			}
			else
			{
				notAiming = aiming ? 0 : notAiming + 1;
				waiting = GeneralsWaitCount.StillWaiting(held, (self.CenterPosition - waitingAt).HorizontalLengthSquared,
					Info.DriftDistance.Length, notAiming, Info.AimGraceTicks);
			}

			if (wait.Tick(waiting, Info.WaitTicks))
				TurnElsewhere(self);
		}

		void TurnElsewhere(Actor self)
		{
			gaveUpAt = waitingAt;
			remembered = Info.WaitTicks;
			GaveUp++;

			var here = self.CenterPosition;
			var weapons = self.TraitsImplementing<Armament>().Where(a => !a.IsTraitDisabled).Select(a => a.Weapon).ToArray();
			var away = (long)Info.AwayDistance.Length * Info.AwayDistance.Length;

			// The nearest, the lowest actor id first among equals. A disguised enemy it cannot see through does not look hostile.
			// Distances are to the nearest point a building can be hit at, not to its middle.
			chosen = self.World.Actors
				.Where(a => a.IsInWorld && !a.IsDead && a.AppearsHostileTo(self) && a.CanBeViewedByPlayer(self.Owner)
					&& (Nearest(a, gaveUpAt) - gaveUpAt).HorizontalLengthSquared > away
					&& !Info.IgnoredTargets.Overlaps(a.GetEnabledTargetTypes())
					&& weapons.Any(w => w.IsValidAgainst(Target.FromActor(a), self.World, self))
					&& !OwnInBlast(self, Nearest(a, here)))
				.OrderBy(a => (Nearest(a, here) - here).HorizontalLengthSquared)
				.ThenBy(a => a.ActorID)
				.FirstOrDefault();

			Go(self);
		}

		static WPos Nearest(Actor target, WPos from)
		{
			return Target.FromActor(target).Positions.OrderBy(p => (p - from).HorizontalLengthSquared).FirstOrDefault();
		}

		// To the chosen enemy, or home when there is none (left).
		void Go(Actor self)
		{
			self.CancelActivity();
			var attack = self.TraitsImplementing<AttackBase>().FirstEnabledTraitOrDefault();
			if (chosen != null && !chosen.IsDead && chosen.IsInWorld && attack != null)
			{
				attack.AttackTarget(Target.FromActor(chosen), AttackSource.Default, false, true);
				return;
			}

			var home = self.World.ActorsHavingTrait<Building>()
				.Where(a => a.Owner == self.Owner && a.IsInWorld && !a.IsDead)
				.OrderBy(a => (a.CenterPosition - self.CenterPosition).HorizontalLengthSquared)
				.ThenBy(a => a.ActorID)
				.FirstOrDefault();
			var move = self.TraitOrDefault<IMove>();
			if (home != null && move != null)
				self.QueueActivity(move.MoveWithinRange(Target.FromActor(home), WDist.FromCells(3)));
		}

		bool OwnInBlast(Actor self, WPos center)
		{
			foreach (var other in self.World.FindActorsOnCircle(center, Info.ClearRadius))
			{
				if (other == self || other.IsDead || !other.IsInWorld || !other.Info.HasTraitInfo<IHealthInfo>())
					continue;

				var shapes = other.EnabledTargetablePositions.OfType<HitShape>().ToList();
				if (shapes.Count != 0 && Info.Counts(self.Owner.RelationshipWith(other.Owner), other.GetEnabledTargetTypes(),
					shapes.Min(s => s.DistanceFromEdge(other, center).Length)))
					return true;
			}

			return false;
		}
	}
}
