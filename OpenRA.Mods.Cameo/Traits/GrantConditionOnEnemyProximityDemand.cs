#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[Desc("Grants a condition to this actor while EnemyProximityDemand says some player owns an EnemyProximity",
		"consumer upgrade (PERF-AURA-02). Used to switch the PhysicalStateAura@EnemyProximity of every unit and",
		"defence off in games where nobody can read the result. Without an EnemyProximityDemand world trait the",
		"condition is always granted, so the aura behaves as before.")]
	public sealed class GrantConditionOnEnemyProximityDemandInfo : TraitInfo
	{
		[FieldLoader.Require]
		[GrantedConditionReference]
		[Desc("The condition to grant while the aura is demanded.")]
		public readonly string Condition = null;

		public override object Create(ActorInitializer init) { return new GrantConditionOnEnemyProximityDemand(this); }
	}

	public sealed class GrantConditionOnEnemyProximityDemand : INotifyCreated, INotifyActorDisposing, IEnemyProximityDemandListener
	{
		readonly GrantConditionOnEnemyProximityDemandInfo info;

		Actor self;
		EnemyProximityDemand demand;
		int conditionToken = Actor.InvalidConditionToken;

		public GrantConditionOnEnemyProximityDemand(GrantConditionOnEnemyProximityDemandInfo info)
		{
			this.info = info;
		}

		void INotifyCreated.Created(Actor self)
		{
			this.self = self;
			demand = self.World.WorldActor?.TraitOrDefault<EnemyProximityDemand>();
			if (demand == null)
			{
				Apply(true);
				return;
			}

			demand.Register(this);
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			demand?.Unregister(this);
			demand = null;
		}

		void IEnemyProximityDemandListener.DemandChanged(bool demanded)
		{
			Apply(demanded);
		}

		void Apply(bool on)
		{
			if (self == null || self.IsDead)
				return;

			if (on && conditionToken == Actor.InvalidConditionToken)
				conditionToken = self.GrantCondition(info.Condition);
			else if (!on && conditionToken != Actor.InvalidConditionToken)
				conditionToken = self.RevokeCondition(conditionToken);
		}
	}
}
