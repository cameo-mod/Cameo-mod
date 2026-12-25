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

using System.Linq;
using OpenRA.Activities;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("GrantConditionOnDeploy that does not pack for an AttackMove while something is shootable from where the unit stands.",
		"A bot squad sends AttackMove again every 50 ticks; each one would otherwise pack the unit before it looked for a target.")]
	public class GeneralsHoldingDeployInfo : GrantConditionOnDeployInfo
	{
		[Desc("Off: pack for an AttackMove at once, as GrantConditionOnDeploy does.")]
		public readonly bool HoldForTarget = true;

		public override object Create(ActorInitializer init) { return new GeneralsHoldingDeploy(init, this); }
	}

	public class GeneralsHoldingDeploy : GrantConditionOnDeploy, IWrapMove
	{
		readonly bool holdForTarget;

		public GeneralsHoldingDeploy(ActorInitializer init, GeneralsHoldingDeployInfo info)
			: base(init, info) { holdForTarget = info.HoldForTarget; }

		// only the first move wrapper on an actor is asked, so this replaces the base trait's own
		Activity IWrapMove.WrapMove(Activity moveInner)
		{
			var activity = new PackThenMove(this);
			activity.Queue(moveInner);
			return activity;
		}

		static bool HoldsForTarget(Actor self)
		{
			var current = self.CurrentActivity;
			if (current is not AttackMoveActivity
				|| current.ActivitiesImplementing<IActivityNotifyStanceChanged>().OfType<AttackFollow.AttackActivity>().Any())
				return false;

			// no moving, no turning away, scan now: only a target it can shoot from here counts
			var autoTarget = self.TraitOrDefault<AutoTarget>();
			return autoTarget != null && autoTarget.ScanForTarget(self, false, true, true).Type != TargetType.Invalid;
		}

		sealed class PackThenMove : Activity
		{
			readonly GeneralsHoldingDeploy deploy;

			public PackThenMove(GeneralsHoldingDeploy deploy)
			{
				ActivityType = ActivityType.Move;
				this.deploy = deploy;
			}

			public override bool Tick(Actor self)
			{
				if (IsCanceling)
					return true;

				// the AttackMove's own scan turns this wait into an attack on the next tick or so
				if (deploy.holdForTarget && HoldsForTarget(self))
					return false;

				if (deploy.DeployState == DeployState.Deployed)
					QueueChild(new DeployInner(deploy));

				return true;
			}
		}
	}

	[Desc("Stock Zero Hour DeployStyleAIUpdate with TurretsFunctionOnlyWhenDeployed (ChinaVehicle.ini ChinaVehicleNukeLauncher, AmericaVehicle.ini",
		"AmericaVehicleSentryDrone): a turreted attack that unpacks by itself once it has a target in range and has stopped, and fires only while deployed.",
		"Packing before a move is GrantConditionOnDeploy's UndeployOnMove. The armaments are never paused, so the attack still knows its range while packed.")]
	public class AttackDeployStyleTurretedInfo : AttackTurretedInfo, Requires<GrantConditionOnDeployInfo>
	{
		public override object Create(ActorInitializer init) { return new AttackDeployStyleTurreted(init.Self, this); }
	}

	public class AttackDeployStyleTurreted : AttackTurreted
	{
		readonly GrantConditionOnDeploy deploy;
		readonly Mobile mobile;
		Activity queued;
		Activity queuedFor;

		public AttackDeployStyleTurreted(Actor self, AttackDeployStyleTurretedInfo info)
			: base(self, info)
		{
			deploy = self.Trait<GrantConditionOnDeploy>();
			mobile = self.TraitOrDefault<Mobile>();
		}

		protected override bool CanAttack(Actor self, in Target target)
		{
			// Packed or half way: no shot, and the turret is left where it rests (base.CanAttack turns it)
			return deploy.DeployState == DeployState.Deployed && base.CanAttack(self, target);
		}

		protected override void Tick(Actor self)
		{
			base.Tick(self);

			if (IsTraitDisabled || IsTraitPaused || !IsAiming || deploy.DeployState != DeployState.Undeployed)
				return;

			if (deploy.IsTraitDisabled || deploy.IsTraitPaused || RequestedTarget.Type == TargetType.Invalid)
				return;

			if (mobile != null && mobile.CurrentMovementTypes.HasFlag(MovementType.Horizontal))
				return;

			// The attack may be nested in an attack-move or a guard, so the unpack is queued under the attack itself
			var attack = self.CurrentActivity?.ActivitiesImplementing<IActivityNotifyStanceChanged>().OfType<AttackActivity>().FirstOrDefault();
			if (attack == null || attack.State == ActivityState.Canceling)
				return;

			if (attack == queuedFor && queued != null && queued.State != ActivityState.Done)
				return;

			queuedFor = attack;
			queued = new DeployForGrantedCondition(self, deploy);
			attack.QueueChild(queued);
		}
	}

	[Desc("Makes GrantConditionOnDeploy take time (stock UnpackTime and PackTime). With Sequence, that sprite body animation is played forwards while",
		"unpacking and backwards while packing; the sequence's Tick sets the speed and should fill the same time. Do not add WithMakeAnimation for this:",
		"it also plays when the actor is built.")]
	public class GeneralsDeployTimerInfo : PausableConditionalTraitInfo
	{
		[Desc("Ticks to unpack.")]
		public readonly int DeployTicks = 83;

		[Desc("Ticks to pack up.")]
		public readonly int UndeployTicks = 83;

		[SequenceReference]
		[Desc("Optional unpack animation on the enabled sprite body.")]
		public readonly string Sequence = null;

		public override object Create(ActorInitializer init) { return new GeneralsDeployTimer(this); }
	}

	public class GeneralsDeployTimer : PausableConditionalTrait<GeneralsDeployTimerInfo>, INotifyDeployTriggered, ITick
	{
		int remaining;
		bool packing;

		public GeneralsDeployTimer(GeneralsDeployTimerInfo info)
			: base(info) { }

		void INotifyDeployTriggered.Deploy(Actor self, bool skipMakeAnim)
		{
			Start(self, false, skipMakeAnim ? 0 : Info.DeployTicks);
		}

		void INotifyDeployTriggered.Undeploy(Actor self, bool skipMakeAnim)
		{
			Start(self, true, skipMakeAnim ? 0 : Info.UndeployTicks);
		}

		void Start(Actor self, bool pack, int ticks)
		{
			packing = pack;
			remaining = ticks;

			if (ticks <= 0)
			{
				Finish(self);
				return;
			}

			if (Info.Sequence == null)
				return;

			// The body changes with the deployed condition, so the body is picked after this frame's condition change
			self.World.AddFrameEndTask(w =>
			{
				if (self.IsDead || !self.IsInWorld)
					return;

				var body = self.TraitsImplementing<WithSpriteBody>().FirstOrDefault(b => !b.IsTraitDisabled);
				if (body == null || !body.DefaultAnimation.HasSequence(body.NormalizeSequence(self, Info.Sequence)))
					return;

				if (packing)
					body.PlayCustomAnimationBackwards(self, Info.Sequence, () => { });
				else
					body.PlayCustomAnimation(self, Info.Sequence, () => { });
			});
		}

		void Finish(Actor self)
		{
			foreach (var n in self.TraitsImplementing<INotifyDeployComplete>())
			{
				if (packing)
					n.FinishedUndeploy(self);
				else
					n.FinishedDeploy(self);
			}
		}

		void ITick.Tick(Actor self)
		{
			if (remaining <= 0 || IsTraitDisabled || IsTraitPaused)
				return;

			if (--remaining == 0)
				Finish(self);
		}
	}

	[Desc("Stock's two warhead buttons on the Nuke Cannon (CommandSet ChinaVehicleNukeCannonCommandSet: NukeWarhead slot 1, NeutronWarhead slot 3, SWITCH_WEAPON).",
		"Grants Condition while the second warhead is chosen. Disabling the trait puts the first warhead back.")]
	public class GeneralsWarheadChoiceInfo : ConditionalTraitInfo
	{
		[FieldLoader.Require]
		[GrantedConditionReference]
		[Desc("Condition granted while the second warhead is chosen.")]
		public readonly string Condition = null;

		public override object Create(ActorInitializer init) { return new GeneralsWarheadChoice(this); }
	}

	public class GeneralsWarheadChoice : ConditionalTrait<GeneralsWarheadChoiceInfo>, IResolveOrder
	{
		public const string FirstOrder = "GeneralsWarheadFirst";
		public const string SecondOrder = "GeneralsWarheadSecond";

		int token = Actor.InvalidConditionToken;

		public bool Second => token != Actor.InvalidConditionToken;

		public GeneralsWarheadChoice(GeneralsWarheadChoiceInfo info)
			: base(info) { }

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (IsTraitDisabled)
				return;

			if (order.OrderString == SecondOrder && !Second)
				token = self.GrantCondition(Info.Condition);
			else if (order.OrderString == FirstOrder && Second)
				token = self.RevokeCondition(token);
		}

		protected override void TraitDisabled(Actor self)
		{
			if (Second)
				token = self.RevokeCondition(token);
		}
	}
}
