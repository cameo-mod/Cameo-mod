#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System.Collections.Immutable;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[TraitLocation(SystemActors.Player)]
	[Desc("Attach to the Player actor. Watches this player's tech tree for the upgrades that unlock the mechanics reading the",
		"EnemyProximity physical state, and reports each one to the EnemyProximityDemand world trait (PERF-AURA-02).",
		"List here EVERY prerequisite that a consumer template (one reading EnemyInProximity / EnemyInMaxProximity)",
		"requires; a consumer missing from this list would never see the aura.")]
	public sealed class EnemyProximityUpgradeWatcherInfo : TraitInfo, Requires<TechTreeInfo>
	{
		[FieldLoader.Require]
		[Desc("Prerequisite names (the upgrade actor names) of the EnemyProximity consumers.")]
		public readonly ImmutableArray<string> Prerequisites = [];

		public override object Create(ActorInitializer init) { return new EnemyProximityUpgradeWatcher(init, this); }
	}

	public sealed class EnemyProximityUpgradeWatcher : INotifyCreated, ITechTreeElement
	{
		public const string KeyPrefix = "enemyproximity_demand_";

		readonly Actor self;
		readonly EnemyProximityUpgradeWatcherInfo info;
		readonly TechTree techTree;
		EnemyProximityDemand demand;

		public EnemyProximityUpgradeWatcher(ActorInitializer init, EnemyProximityUpgradeWatcherInfo info)
		{
			self = init.Self;
			this.info = info;
			techTree = self.Trait<TechTree>();
		}

		void INotifyCreated.Created(Actor self)
		{
			demand = self.World.WorldActor?.TraitOrDefault<EnemyProximityDemand>();
			if (demand == null)
				return;

			foreach (var prerequisite in info.Prerequisites)
			{
				var key = KeyPrefix + prerequisite;
				techTree.Add(key, [prerequisite], 0, this);

				// Same as GrantConditionOnPrerequisiteManager.Register: report the state at registration.
				if (techTree.HasPrerequisites([prerequisite]))
					demand.SetUpgrade(self.ActorID, key, true);
			}
		}

		void ITechTreeElement.PrerequisitesAvailable(string key)
		{
			demand?.SetUpgrade(self.ActorID, key, true);
		}

		void ITechTreeElement.PrerequisitesUnavailable(string key)
		{
			demand?.SetUpgrade(self.ActorID, key, false);
		}

		void ITechTreeElement.PrerequisitesItemHidden(string key) { }
		void ITechTreeElement.PrerequisitesItemVisible(string key) { }
	}
}
