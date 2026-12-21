#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Activities;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Scripting;
using OpenRA.Traits;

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
		public readonly string OrderVoice = null;

		public override object Create(ActorInitializer init) { return new FireArmamentAtPositionPower(init.Self, this); }
	}

	/// <summary>The power's charge. It is held full while the unit works on a volley and restarts when the volley ends; a volley that never starts gives the charge back.</summary>
	public class FireArmamentAtPositionInstance : SupportPowerInstance
	{
		readonly FireArmamentAtPositionPower power;

		public FireArmamentAtPositionInstance(string key, SupportPowerInfo info, SupportPowerManager manager, FireArmamentAtPositionPower power)
			: base(key, info, manager)
		{
			this.power = power;
		}

		public override void Tick()
		{
			base.Tick();
			if (power.Busy)
				remainingSubTicks = TotalTicks * 100;
		}

		public override void Activate(Order order)
		{
			if (power.Busy)
				return;

			base.Activate(order);
		}

		public void Refund() { remainingSubTicks = 0; }
	}

	public class FireArmamentAtPositionPower : SupportPower, INotifyBurstComplete
	{
		public readonly FireArmamentAtPositionPowerInfo info;
		public bool Busy;
		public bool BurstDone;
		FireArmamentAtPositionInstance instance;

		public FireArmamentAtPositionPower(Actor self, FireArmamentAtPositionPowerInfo info)
			: base(self, info)
		{
			this.info = info;
		}

		public override SupportPowerInstance CreateInstance(string key, SupportPowerManager manager)
		{
			instance = new FireArmamentAtPositionInstance(key, info, manager, this);
			return instance;
		}

		public static void Say(Actor self, string phrase)
		{
			if (phrase == null)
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

		public void Refund() { instance?.Refund(); }

		public void Finished() { instance?.ResetTimer(); }

		public override void SelectTarget(Actor self, string order, SupportPowerManager manager)
		{
			Say(self, info.ModeVoice);
			base.SelectTarget(self, order, manager);
		}

		public override void Activate(Actor self, Order order, SupportPowerManager manager)
		{
			if (!CanStart(self))
			{
				Refund();
				return;
			}

			base.Activate(self, order, manager);
			Start(self, order.Target.CenterPosition);
		}

		bool CanStart(Actor self)
		{
			return !Busy && !self.IsDead && self.IsInWorld && FindArmament() != null;
		}

		void Start(Actor self, WPos position)
		{
			Busy = true;
			BurstDone = false;
			self.QueueActivity(false, new FireArmamentAtPosition(self, this, position));
		}

		/// <summary>Starts a volley at a position without the charge: the scripting entry the proof game uses. False when the unit is busy, dead or has no such armament.</summary>
		public bool StartAt(Actor self, WPos position)
		{
			if (!CanStart(self))
				return false;

			Start(self, position);
			return true;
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

		public FireArmamentAtPosition(Actor self, FireArmamentAtPositionPower power, WPos position)
		{
			this.power = power;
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

			if (IsCanceling && clock.CanInterrupt)
				return true;

			var target = Target.FromPos(position);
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

			var fired = armament.CheckFire(self, facing, target);
			if (fired && !started)
			{
				started = true;
				IsInterruptible = false;
				FireArmamentAtPositionPower.Say(self, info.OrderVoice);
			}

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

			power.Busy = false;
			if (clock != null && clock.Fired)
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
