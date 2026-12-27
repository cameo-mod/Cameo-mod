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
using OpenRA.Activities;
using OpenRA.Graphics;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Scripting;
using OpenRA.Traits;
using Util = OpenRA.Mods.Common.Util;

namespace OpenRA.Mods.Generals.Traits
{
	public enum PodVolleyPhase { Approach, Fire, Done }

	public enum PodVolleyEvent { None, Started, Completed, Aborted }

	/// <summary>
	/// The Comanche's Fire Rocket Pods button as a timeline with no engine type in it (retail Command_AmericaVehicleComancheFireRocketPods: FIRE_WEAPON TERTIARY at a position,
	/// the slot locked until the clip is empty). Approach until the target is in range, then fire until the armament reports its burst done; a volley that never starts gives the charge back.
	/// </summary>
	public sealed class PodVolleyClock
	{
		readonly int approachLimit;
		readonly int fireLimit;
		int ticks;

		public PodVolleyPhase Phase { get; private set; }

		/// <summary>True once the armament has fired at least once. After that the volley can no longer be given back.</summary>
		public bool Fired { get; private set; }

		public PodVolleyClock(int approachLimitTicks, int fireLimitTicks)
		{
			approachLimit = Math.Max(1, approachLimitTicks);
			fireLimit = Math.Max(1, fireLimitTicks);
			Phase = PodVolleyPhase.Approach;
		}

		/// <summary>
		/// One tick. inRange: the position is inside the armament's range; fired: the armament fired this tick; burstDone: the armament reported the end of its burst.
		/// A fire phase that runs out of ticks after a shot ends as Completed (the charge was spent), before any shot as Aborted.
		/// </summary>
		public PodVolleyEvent Tick(bool inRange, bool fired, bool burstDone)
		{
			switch (Phase)
			{
				case PodVolleyPhase.Approach:
					if (inRange)
					{
						if (fired)
							Fired = true;

						Phase = PodVolleyPhase.Fire;
						ticks = 0;
						return PodVolleyEvent.Started;
					}

					if (++ticks >= approachLimit)
					{
						Phase = PodVolleyPhase.Done;
						return PodVolleyEvent.Aborted;
					}

					return PodVolleyEvent.None;

				case PodVolleyPhase.Fire:
					if (fired)
						Fired = true;

					if (burstDone && Fired)
					{
						Phase = PodVolleyPhase.Done;
						return PodVolleyEvent.Completed;
					}

					if (++ticks >= fireLimit)
					{
						Phase = PodVolleyPhase.Done;
						return Fired ? PodVolleyEvent.Completed : PodVolleyEvent.Aborted;
					}

					return PodVolleyEvent.None;

				default:
					return PodVolleyEvent.None;
			}
		}

		/// <summary>An order that moves the actor away is allowed until the first shot; retail locks the slot until the clip is empty.</summary>
		public bool CanInterrupt => !Fired;
	}

	public static class PodVolleyRules
	{
		/// <summary>The most ticks a whole burst can need: the delays between its shots plus a slack for a paused or reloading armament.</summary>
		public static int FireBudget(int burst, IReadOnlyList<int> burstDelays, int slack)
		{
			IReadOnlyList<int> delays = burstDelays == null || burstDelays.Count == 0 ? new[] { 0 } : burstDelays;
			var total = 0;
			for (var i = 0; i < Math.Max(0, burst - 1); i++)
				total += delays.Count == 1 ? delays[0] : delays[Math.Min(i, delays.Count - 1)];

			return total + Math.Max(0, slack);
		}
	}

	[Desc("A support power button on a unit that fires one of the unit's armaments at a clicked position (Zero Hour's Comanche Fire Rocket Pods). The armament is left out of the unit's AttackBase Armaments, so it never fires by itself.")]
	public class FireArmamentAtPositionPowerInfo : SupportPowerInfo
	{
		[Desc("Name of the armament to fire (the Name: of the Armament trait).")]
		public readonly string Armament = "pods";

		[Desc("Ticks the unit may spend getting into range of the position before the volley is given back.")]
		public readonly int ApproachTicks = 600;

		[Desc("Extra ticks on top of the burst's own delays that a volley may take (a paused armament waits for the unit to hold still).")]
		public readonly int FireSlackTicks = 240;

		[Desc("How closely the unit must face the position before it fires.")]
		public readonly WAngle FacingTolerance = new WAngle(20);

		[Desc("Closer than the armament's range by this much when approaching, so the position stays in range while the unit settles.")]
		public readonly WDist RangeMargin = new WDist(512);

		[Desc("Condition the unit has from the start of the order until the volley is over.")]
		public readonly string FiringCondition = "pods-firing";

		[Desc("Voice phrases of the unit's voice set: when the button is picked, and when the unit takes the order.")]
		[VoiceReference]
		public readonly string ModeVoice = null;

		[VoiceReference]
		[Desc("Voice phrase played when the unit takes the order.")]
		public readonly string OrderVoice = null;

		[Desc("The button asks for an actor instead of a spot: only actors the armament's weapon accepts, in these relationships, can be clicked (Zero Hour's Hacker, Disable Building).")]
		public readonly bool TargetsActors = false;

		[Desc("Relationships of the actors that can be picked when TargetsActors is set.")]
		public readonly PlayerRelationship TargetRelationships = PlayerRelationship.Enemy;

		[Desc("With TargetsActors: after the first shot the unit stands still and fires again on the same actor whenever the armament has reloaded, until another order, until the power",
			"is disabled (Deploy), or the actor dies or stops being a valid target. The charge is ready again from the first shot, so another actor can be picked at any time.")]
		public readonly bool Repeats = false;

		[Desc("Played once where the unit stands when a repeating order first fires.")]
		public readonly string RepeatStartSound = null;

		[Desc("Ticks in range before the first shot: unpacking, then preparing. With either above 0 the order line is spoken when the order is given.")]
		public readonly int UnpackTicks = 0;
		[Desc("Ticks of preparing in range, after unpacking and before the first shot.")]
		public readonly int PrepareTicks = 0;

		[Desc("Condition the unit has from the start of that wait until the order ends.")]
		[GrantedConditionReference]
		public readonly string WorkingCondition = null;

		[Desc("Played where the unit stands as that wait starts, and when an order that got that far ends by itself.")]
		public readonly string UnpackSound = null;
		[Desc("Sound played where the unit stands when an order that got that far ends by itself.")]
		public readonly string PackSound = null;

		public override object Create(ActorInitializer init) { return new FireArmamentAtPositionPower(init.Self, this); }
	}

	/// <summary>One button for every unit that has the power (Zero Hour shows one), each unit keeping its own charge: it is ready when any of them can take an order.</summary>
	public class FireArmamentAtPositionInstance : SupportPowerInstance
	{
		public FireArmamentAtPositionInstance(string key, SupportPowerInfo info, SupportPowerManager manager)
			: base(key, info, manager) { }

		IEnumerable<FireArmamentAtPositionPower> Units()
		{
			return Instances.OfType<FireArmamentAtPositionPower>().Where(p => !p.IsTraitDisabled && !p.IsTraitPaused && p.Self.IsInWorld && !p.Self.IsDead);
		}

		/// <summary>The shorter of two waits in ticks; -1 means there is none yet.</summary>
		public static int Shorter(int soFar, int wait) { return soFar < 0 || wait < soFar ? wait : soFar; }

		public override void Tick()
		{
			// the same units as Units(), walked without building a list: this runs every tick
			var shortest = -1;
			for (var i = 0; i < Instances.Count; i++)
				if (Instances[i] is FireArmamentAtPositionPower p && !p.IsTraitDisabled && !p.IsTraitPaused && p.Self.IsInWorld && !p.Self.IsDead)
					shortest = Shorter(shortest, p.WaitTicks);

			if (shortest >= 0)
				remainingSubTicks = shortest * 100;

			base.Tick();
		}

		public override void Activate(Order order)
		{
			if (!Ready)
				return;

			// the nearest unit that is free; one already holding a building is taken only when no other is
			var unit = Units().Where(u => u.WaitTicks == 0)
				.OrderBy(u => u.Repeating)
				.ThenBy(u => order.Target.Type == TargetType.Invalid ? 0 : (u.Self.CenterPosition - order.Target.CenterPosition).HorizontalLengthSquared)
				.ThenBy(u => u.Self.ActorID)
				.FirstOrDefault();

			unit?.Activate(unit.Self, order, Manager);
		}
	}

	public class FireArmamentAtPositionPower : SupportPower, INotifyBurstComplete
	{
		public readonly FireArmamentAtPositionPowerInfo info;
		public bool Busy;

		// a repeating order has fired: the button is ready again and may take the unit over; Generation tells an ended order whether a newer one owns the button
		public bool Repeating;
		public int Generation;
		public bool BurstDone;

		/// <summary>The world tick from which this unit's own charge is full.</summary>
		public int ReadyTick;

		public int WaitTicks => Busy && !Repeating ? info.ChargeInterval : Math.Max(0, ReadyTick - Self.World.WorldTick);

		public FireArmamentAtPositionPower(Actor self, FireArmamentAtPositionPowerInfo info)
			: base(self, info)
		{
			this.info = info;
		}

		public override SupportPowerInstance CreateInstance(string key, SupportPowerManager manager)
		{
			return new FireArmamentAtPositionInstance(key, info, manager);
		}

		public static void Say(Actor self, string phrase)
		{
			// Only the owner hears a unit's order line (Zero Hour's "ui voice player"); the volley calls this on every client.
			if (phrase == null || self.Owner != self.World.LocalPlayer)
				return;

			foreach (var v in self.TraitsImplementing<IVoiced>())
				if (v.PlayVoice(self, phrase, self.Owner.Faction.InternalName))
					return;
		}

		public Armament FindArmament()
		{
			return Self.TraitsImplementing<Armament>().FirstOrDefault(a => a.Info.Name == info.Armament);
		}

		void INotifyBurstComplete.FiredBurst(Actor self, in Target target, Armament a)
		{
			if (a.Info.Name == info.Armament)
				BurstDone = true;
		}

		public void Refund() { ReadyTick = 0; }

		public void Finished() { ReadyTick = Self.World.WorldTick + info.ChargeInterval; }

		public override void SelectTarget(Actor self, string order, SupportPowerManager manager)
		{
			Say(self, info.ModeVoice);
			if (info.TargetsActors)
				self.World.OrderGenerator = new SelectPowerActorTarget(order, manager, this);
			else
				base.SelectTarget(self, order, manager);
		}

		public bool CanTargetActor(Actor victim)
		{
			var armament = FindArmament();
			return armament != null && victim != null && victim.IsInWorld && !victim.IsDead
				&& info.TargetRelationships.HasRelationship(Self.Owner.RelationshipWith(victim.Owner))
				&& armament.Weapon.IsValidAgainst(Target.FromActor(victim), Self.World, Self);
		}

		public override void Activate(Actor self, Order order, SupportPowerManager manager)
		{
			if (!CanStart(self))
			{
				Refund();
				return;
			}

			Actor victim = null;
			if (info.TargetsActors)
			{
				victim = order.Target.Type == TargetType.Actor ? order.Target.Actor : null;
				if (!CanTargetActor(victim))
				{
					Refund();
					return;
				}
			}

			base.Activate(self, order, manager);
			Start(self, victim != null ? victim.CenterPosition : order.Target.CenterPosition, victim);
			if (info.UnpackTicks + info.PrepareTicks > 0)
				Say(self, info.OrderVoice);
		}

		bool CanStart(Actor self)
		{
			return (!Busy || Repeating) && !self.IsDead && self.IsInWorld && FindArmament() != null;
		}

		void Start(Actor self, WPos position, Actor victim = null)
		{
			Generation++;
			Repeating = false;
			Busy = true;
			BurstDone = false;
			self.QueueActivity(false, new FireArmamentAtPosition(self, this, position, victim));
		}

		/// <summary>Starts a volley at a position without the charge: the entry for scripts. False when the unit is busy, dead or has no such armament.</summary>
		public bool StartAt(Actor self, WPos position)
		{
			if (!CanStart(self))
				return false;

			Start(self, position);
			return true;
		}
	}

	sealed class SelectPowerActorTarget : OrderGenerator
	{
		readonly SupportPowerManager manager;
		readonly FireArmamentAtPositionPower power;
		readonly string key;

		protected override MouseActionType ActionType => MouseActionType.SupportPower;

		public SelectPowerActorTarget(string key, SupportPowerManager manager, FireArmamentAtPositionPower power)
			: base(manager.Self.World)
		{
			this.key = key;
			this.manager = manager;
			this.power = power;
		}

		Actor Pick(World world, MouseInput input)
		{
			return world.ScreenMap.ActorsAtMouse(input).Select(e => e.Actor).FirstOrDefault(a => !world.FogObscures(a) && power.CanTargetActor(a));
		}

		protected override IEnumerable<Order> OrderInner(World world, CPos cell, int2 worldPixel, MouseInput input)
		{
			if (input.Button == Game.Settings.Game.ResolveCancelButton(MouseActionType.SupportPower))
			{
				world.CancelInputMode();
				yield break;
			}

			var victim = Pick(world, input);
			if (victim == null)
				yield break;

			world.CancelInputMode();
			yield return new Order(key, manager.Self, Target.FromActor(victim), false) { SuppressVisualFeedback = true };
		}

		protected override void Tick(World world)
		{
			if (!manager.Powers.TryGetValue(key, out var p) || !p.Active || !p.Ready)
				world.CancelInputMode();
		}

		protected override IEnumerable<IRenderable> Render(WorldRenderer wr, World world) { yield break; }

		protected override IEnumerable<IRenderable> RenderAboveShroud(WorldRenderer wr, World world) { yield break; }

		protected override IEnumerable<IRenderable> RenderAnnotations(WorldRenderer wr, World world) { yield break; }

		protected override string GetCursor(World world, CPos cell, int2 worldPixel, MouseInput input)
		{
			return Pick(world, input) != null ? power.info.Cursor : power.info.BlockedCursor;
		}
	}

	[ScriptPropertyGroup("Support Powers")]
	public class FireArmamentAtPositionProperties : ScriptActorProperties, Requires<FireArmamentAtPositionPowerInfo>
	{
		readonly FireArmamentAtPositionPower power;

		public FireArmamentAtPositionProperties(ScriptContext context, Actor self)
			: base(context, self)
		{
			power = self.TraitsImplementing<FireArmamentAtPositionPower>().First();
		}

		[Desc("Start the unit's armament volley at a world position, as the button does but without the charge. False when the unit is busy, dead or has no such armament.")]
		public bool FireArmamentAt(WPos target)
		{
			return power.StartAt(Self, target);
		}
	}

	/// <summary>Go into range of the position, turn to it, and fire the armament until its burst is done.</summary>
	public class FireArmamentAtPosition : Activity
	{
		readonly FireArmamentAtPositionPower power;
		readonly FireArmamentAtPositionPowerInfo info;
		readonly WPos position;
		readonly IMove move;
		readonly IFacing facing;
		Armament armament;
		PodVolleyClock clock;
		int token = Actor.InvalidConditionToken;
		int approaches;
		bool started;

		readonly Actor victim;
		readonly int generation;
		int waited;
		int working = Actor.InvalidConditionToken;

		bool Holds => victim != null && info.Repeats;

		public FireArmamentAtPosition(Actor self, FireArmamentAtPositionPower power, WPos position, Actor victim = null)
		{
			this.victim = victim;
			this.power = power;
			generation = power.Generation;
			info = power.info;
			this.position = position;
			move = self.TraitOrDefault<IMove>();
			facing = self.TraitOrDefault<IFacing>();
			IsInterruptible = true;
			ActivityType = ActivityType.Attack;
		}

		public override bool Tick(Actor self)
		{
			if (armament == null)
			{
				armament = power.FindArmament();
				if (armament == null || facing == null)
					return true;

				var budget = PodVolleyRules.FireBudget(armament.Weapon.Burst, armament.Weapon.BurstDelays, info.FireSlackTicks);
				clock = new PodVolleyClock(info.ApproachTicks, budget);
				if (!string.IsNullOrEmpty(info.FiringCondition))
					token = self.GrantCondition(info.FiringCondition);
			}

			if (IsCanceling && (clock.CanInterrupt || Holds))
				return true;

			if (Holds && power.IsTraitDisabled)
				return true;

			// an actor that died or changed side before the shot: the order ends and OnLastRun gives the charge back
			if (victim != null && (Holds || !clock.Fired) && !power.CanTargetActor(victim))
				return true;

			var target = victim != null ? Target.FromActor(victim) : Target.FromPos(position);
			var inRange = target.IsInRange(self.CenterPosition, armament.MaxRange());

			if (clock.Phase == PodVolleyPhase.Approach && !inRange)
			{
				if (move != null && approaches++ < 6)
				{
					var range = armament.MaxRange() - info.RangeMargin;
					QueueChild(move.MoveWithinRange(target, range.Length > 0 ? range : armament.MaxRange(), position));
					return false;
				}

				return true;
			}

			var desired = (position - self.CenterPosition).Yaw;
			if (!Util.FacingWithinTolerance(facing.Facing, desired, info.FacingTolerance))
			{
				QueueChild(new Turn(self, desired));
				return false;
			}

			// retail: unpack, then prepare, before the first effect
			if (!started && waited < info.UnpackTicks + info.PrepareTicks)
			{
				if (working == Actor.InvalidConditionToken && !string.IsNullOrEmpty(info.WorkingCondition))
					working = self.GrantCondition(info.WorkingCondition);

				if (waited++ == 0 && info.UnpackSound != null)
					Game.Sound.Play(SoundType.World, info.UnpackSound, self.CenterPosition);

				return false;
			}

			var fired = armament.CheckFire(self, facing, target);
			if (fired && !started)
			{
				started = true;
				if (Holds)
				{
					power.Repeating = true;
					power.Refund();
					if (info.RepeatStartSound != null)
						Game.Sound.Play(SoundType.World, info.RepeatStartSound, self.CenterPosition);
				}
				else
					IsInterruptible = false;

				if (info.UnpackTicks + info.PrepareTicks == 0)
					FireArmamentAtPositionPower.Say(self, info.OrderVoice);
			}

			// it keeps standing where it is and fires again as the armament reloads
			if (Holds && started)
				return !inRange;

			switch (clock.Tick(inRange, fired, power.BurstDone))
			{
				case PodVolleyEvent.Aborted:
					return true;
				case PodVolleyEvent.Completed:
					return true;
			}

			return false;
		}

		protected override void OnLastRun(Actor self)
		{
			if (token != Actor.InvalidConditionToken)
				token = self.RevokeCondition(token);

			if (working != Actor.InvalidConditionToken)
				working = self.RevokeCondition(working);

			if (waited > 0 && !IsCanceling && info.PackSound != null)
				Game.Sound.Play(SoundType.World, info.PackSound, self.CenterPosition);

			// a newer order has the button: leave its state alone
			if (power.Generation != generation)
				return;

			power.Busy = false;
			if (power.Repeating)
				power.Repeating = false;
			else if (clock != null && clock.Fired)
				power.Finished();
			else
				power.Refund();
		}

		protected override void OnActorDispose(Actor self)
		{
			power.Busy = false;
		}

		public override IEnumerable<TargetLineNode> TargetLineNodes(Actor self)
		{
			yield return new TargetLineNode(Target.FromPos(position), Color.Red);
		}
	}
}
