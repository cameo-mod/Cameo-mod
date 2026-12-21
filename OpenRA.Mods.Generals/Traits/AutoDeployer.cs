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
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	[Flags]
	public enum AutoDeployTrigger
	{
		None = 0,
		Attack = 1,
		Damage = 2,
	}

	[Desc("Deploys the actor by itself when it attacks or is hurt, then undeploys again after ",
		"a while. Written for the Generals content, which uses it on units that dig in under ",
		"fire. GrantConditionOnDeploy on the same actor is OPTIONAL: without it this trait ",
		"does nothing, which is what every code path below already assumes.")]
	// Deliberately NOT Requires<GrantConditionOnDeployInfo>. That requirement was here
	// first and it is stricter than the implementation: `deploy` is fetched with
	// TraitOrDefault and every path guards `deploy == null`. Meanwhile
	// ActorInfo.TraitsInConstructOrder() throws for an unsatisfied Requires the first time
	// an actor of that type is CREATED, not at load, so the mismatch cost 33 Generals
	// actors, among them the Emperor Overlord and every Battle Bus variant, the ability to
	// exist at all: they booted, passed --check-yaml, and threw the moment one was built.
	public class AutoDeployerInfo : PausableConditionalTraitInfo
	{
		[Desc("What makes the actor consider deploying.")]
		public readonly AutoDeployTrigger DeployTriggers = AutoDeployTrigger.Attack;

		[Desc("Percent chance of deploying each time a trigger fires.")]
		public readonly int DeployChance = 100;

		[Desc("Ticks to stay deployed before undeploying on its own. Zero stays deployed.")]
		public readonly int DeployTicks = 0;

		[Desc("Ticks after undeploying before it will consider deploying again.")]
		public readonly int UndeployTicks = 0;

		public override object Create(ActorInitializer init) { return new AutoDeployer(init, this); }
	}

	public class AutoDeployer : PausableConditionalTrait<AutoDeployerInfo>, INotifyAttack, INotifyDamage, ITick
	{
		readonly GrantConditionOnDeploy deploy;
		int deployedFor;
		int cooldown;

		public AutoDeployer(ActorInitializer init, AutoDeployerInfo info)
			: base(info)
		{
			deploy = init.Self.TraitOrDefault<GrantConditionOnDeploy>();
		}

		void Trigger(Actor self, AutoDeployTrigger trigger)
		{
			if (IsTraitDisabled || IsTraitPaused || deploy == null)
				return;

			if (!Info.DeployTriggers.HasFlag(trigger) || cooldown > 0)
				return;

			if (deploy.DeployState != DeployState.Undeployed)
				return;

			if (self.World.SharedRandom.Next(100) >= Info.DeployChance)
				return;

			Queue(self);
			deployedFor = Info.DeployTicks;
		}

		void Queue(Actor self)
		{
			var activity = new DeployForGrantedCondition(self, deploy);
			if (self.CurrentActivity == null || !self.CurrentActivity.ChildHasPriority)
				self.QueueActivity(false, activity);
			else
				self.CurrentActivity.QueueChild(activity);
		}

		void ITick.Tick(Actor self)
		{
			if (cooldown > 0)
				cooldown--;

			if (IsTraitDisabled || IsTraitPaused || deploy == null || Info.DeployTicks <= 0)
				return;

			if (deploy.DeployState != DeployState.Deployed)
				return;

			if (--deployedFor > 0)
				return;

			Queue(self);
			cooldown = Info.UndeployTicks;
		}

		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel)
		{
			Trigger(self, AutoDeployTrigger.Attack);
		}

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel) { }

		void INotifyDamage.Damaged(Actor self, AttackInfo e)
		{
			if (e.Damage.Value > 0)
				Trigger(self, AutoDeployTrigger.Damage);
		}
	}
}
