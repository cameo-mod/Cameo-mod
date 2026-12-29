#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[Desc("One aircraft queue per Gravity Stabilizer. Only a local Starport can offer or deliver capital aircraft.")]
	public sealed class ScrinStarportProductionQueueInfo : ProductionQueueInfo, IObservesVariablesInfo
	{
		public override object Create(ActorInitializer init) => new ScrinStarportProductionQueue(init, this);
	}

	public sealed class ScrinStarportProductionQueue : ProductionQueue, IObservesVariables, ITechTreeElement
	{
		const string CapitalType = "ScrinCapitalAircraft";
		readonly Dictionary<ActorInfo, ProductionState> locked = [];
		Production capitalProducer;

		public ScrinStarportProductionQueue(ActorInitializer init, ScrinStarportProductionQueueInfo info)
			: base(init, info) { }

		IEnumerable<VariableObserver> IObservesVariables.GetVariableObservers()
		{
			// The base queue has populated Producible by now. Observe the producer's own
			// condition so that the order of the two condition callbacks doesn't matter.
			capitalProducer = Actor.TraitsImplementing<Production>().SingleOrDefault(p => p.Info.Produces.Contains(CapitalType));
			var condition = capitalProducer?.Info.RequiresCondition;
			if (condition == null)
			{
				SetStarport(false);
				yield break;
			}

			yield return new VariableObserver((_, vars) => SetStarport(condition.Evaluate(vars)), condition.Variables);
		}

		void SetStarport(bool installed)
		{
			// AllItems, BuildableItems, AnyItemsToBuild and even nonvirtual CanBuild
			// read this dictionary. Keep the base cached queries and tick path intact.
			if (installed)
			{
				// Restore in reverse removal order to reuse the original dictionary slots.
				foreach (var pair in locked.Reverse())
					Producible.Add(pair.Key, pair.Value);

				locked.Clear();
				return;
			}

			foreach (var pair in Producible)
				if (BuildableInfo.GetTraitForQueue(pair.Key, Info.Type)?.BuildAtProductionType == CapitalType)
					locked[pair.Key] = pair.Value;

			foreach (var unit in locked.Keys)
				Producible.Remove(unit);
		}

		// TechTree only sends changes. Keep watching locked products so a second site
		// can unlock immediately even when the player already owns another Starport.
		ProductionState LockedState(string key)
		{
			var unit = Actor.World.Map.Rules.Actors[key];
			if (!locked.TryGetValue(unit, out var state))
				return null;

			// Capture rebuilds Producible before the new owner's initial notifications.
			if (Producible.Remove(unit, out var fresh))
			{
				locked[unit] = fresh;
				return fresh;
			}

			return state;
		}

		void ITechTreeElement.PrerequisitesAvailable(string key)
		{
			if (LockedState(key) is { } state)
				state.Buildable = true;
			else
				PrerequisitesAvailable(key);
		}

		void ITechTreeElement.PrerequisitesUnavailable(string key)
		{
			if (LockedState(key) is { } state)
				state.Buildable = false;
			else
				PrerequisitesUnavailable(key);
		}

		void ITechTreeElement.PrerequisitesItemHidden(string key)
		{
			if (LockedState(key) is { } state)
				state.Visible = false;
			else
				PrerequisitesItemHidden(key);
		}

		void ITechTreeElement.PrerequisitesItemVisible(string key)
		{
			if (LockedState(key) is { } state)
				state.Visible = true;
			else
				PrerequisitesItemVisible(key);
		}

		protected override void BeginProduction(ProductionItem item, bool hasPriority)
		{
			base.BeginProduction(item, hasPriority);

			// Remember eligibility at admission. If the last prerequisite disappears
			// before the next tick, the base queue could otherwise compare two empty
			// sets and keep charging for an aircraft that cannot leave this site.
			CancelUnbuildableItems();
		}

		public override TraitPair<Production> MostLikelyProducer()
		{
			return productionTraits.Length == 0 || productionTraits[0].IsTraitDisabled
				? default : new TraitPair<Production>(Actor, productionTraits[0]);
		}

		protected override bool BuildUnit(ActorInfo unit)
		{
			if (!Actor.IsInWorld || Actor.IsDead)
			{
				CancelProduction(unit.Name, 1);
				return false;
			}

			// Only the current paid head may finish. Leave a late tech loss to the
			// base queue's normal cancellation/refund pass on the next tick.
			var item = CurrentItem();
			if (item == null || !item.Done || item.ActorInfo != unit || !CanBuild(unit))
				return false;

			// The default producer search can fall back to a different building. Here
			// the selected site must use its own matching exit, even under AllTech.
			var type = item.BuildableInfo.BuildAtProductionType ?? Info.Type;
			var producer = type == CapitalType ? capitalProducer : MostLikelyProducer().Trait;
			if (producer == null || producer.IsTraitDisabled || producer.IsTraitPaused || !producer.Info.Produces.Contains(type))
				return false;

			var inits = new TypeDictionary
			{
				new OwnerInit(Actor.Owner),
				new FactionInit(BuildableInfo.GetInitialFaction(unit, Faction))
			};

			if (!producer.Produce(Actor, unit, type, inits, item.TotalCost))
				return false;

			EndProduction(item);
			return true;
		}
	}
}
