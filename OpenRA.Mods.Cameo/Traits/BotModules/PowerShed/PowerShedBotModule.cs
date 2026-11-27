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
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// RM-06 PowerShed (Opus, user rule). Row power_shed (AblationIds.PowerShed), code default off, @generic sets it on.
	// While power is negative: sheds the minimum set of toggleable buildings class by class in ClassOrder (data in YAML).
	// Inside a class: highest drain first. Tech and busy production: duplicate hosts first, and the last powered host of an
	// active queue type goes last (keep-one). Restores in reverse as soon as there is surplus.
	// Never sheds: power plants (gain <= 0), yards, refineries, silos (not in any class list), the 71 non-toggleable
	// consumers and the 5 unclassified buildings (not in any class list). Nothing is persisted: the shed set is rebuilt
	// from each building's powered-down state (Gain() sign) on every recompute.
	[TraitLocation(SystemActors.Player)]
	[Desc("RM-06 PowerShed: while power is negative, toggles off the minimum set of buildings in ClassOrder order, and re-enables in reverse as soon as there is surplus.",
		"genericbot only. The engine PowerDownBotModule stays for classicbot.")]
	public class PowerShedBotModuleInfo : ConditionalTraitInfo
	{
		[Desc("Code default off. @generic sets it on. Off = no shedding (ablation row power_shed).")]
		public readonly bool Enabled = false;

		[Desc("Minimum ticks between two recomputes (event cache: a recompute also needs a power change, a building added or lost, or a defence damaged).")]
		public readonly int Interval = 25;

		[Desc("Minimum ticks between two toggles of the same building.")]
		public readonly int ToggleHysteresisTicks = 75;

		[Desc("Maximum toggle orders issued per recompute.")]
		public readonly int MaxOrdersPerEvaluation = 4;

		[Desc("Class production_busy_lowcash only sheds while cash is below this.")]
		public readonly int BusyProductionCashCeiling = 1000;

		[Desc("Cells beyond weapon range that still count as engaged for a defence (idle test).")]
		public readonly int DefenceRangeMarginCells = 4;

		[Desc("Ticks after the last observed damage during which a defence stays engaged.")]
		public readonly int DefenceDamageWindowTicks = 150;

		[Desc("Radius in cells in which a damaged own unit keeps a repair pad or service depot busy.")]
		public readonly int RepairReachCells = 2;

		[Desc("Cells within which a visible enemy stealth unit keeps a detector or generator busy.")]
		public readonly int StealthWatchCells = 12;

		[Desc("Shed classes, first to last. Keys: support_idle, defence_idle, production_idle, production_busy_lowcash,",
			"superweapon, defence_armed, passive_income, tech_idle, tech_busy. Unknown keys are ignored.")]
		public readonly string[] ClassOrder = [];

		[Desc("Repair pads and service depots (class support_idle).")]
		public readonly FrozenSet<string> SupportTypes = [];

		[Desc("Shootable defences (classes defence_idle and defence_armed).")]
		public readonly FrozenSet<string> DefenceTypes = [];

		[Desc("Gap, stealth and detector buildings (class defence_idle).")]
		public readonly FrozenSet<string> UtilityTypes = [];

		[Desc("Production buildings with a unit queue (classes production_idle and production_busy_lowcash).")]
		public readonly FrozenSet<string> ProductionTypes = [];

		[Desc("Superweapon and support-power buildings (class superweapon).")]
		public readonly FrozenSet<string> SuperweaponTypes = [];

		[Desc("Passive income buildings with no production queue (class passive_income).")]
		public readonly FrozenSet<string> PassiveTypes = [];

		[Desc("Buildings with a research, upgrade or add-on queue (classes tech_idle and tech_busy).")]
		public readonly FrozenSet<string> TechTypes = [];

		[Desc("Order used by ToggleConditionOnOrder.")]
		public readonly string PowerDownOrder = "PowerDown";

		public override object Create(ActorInitializer init) { return new PowerShedBotModule(init.Self, this); }
	}

	public class PowerShedBotModule : ConditionalTrait<PowerShedBotModuleInfo>, IBotTick, INotifyActorDisposing
	{
		public enum ShedClass { SupportIdle, DefenceIdle, ProductionIdle, ProductionBusyLowCash, Superweapon, DefenceArmed, PassiveIncome, TechIdle, TechBusy }

		// Classes 1-5: the only classes that may cover a deficit when a shed defence is re-enabled.
		static readonly ShedClass[] CoverClasses =
		[
			ShedClass.SupportIdle, ShedClass.DefenceIdle, ShedClass.ProductionIdle, ShedClass.ProductionBusyLowCash, ShedClass.Superweapon,
		];

		readonly World world;
		readonly OpenRA.Player player;
		readonly ActorIndex.OwnerAndNamesAndTrait<ToggleConditionOnOrderInfo> togglable;
		readonly ShedClass[] order;
		AblationLatch ablation;

		// Buildings this module has toggled off, in shed order (restore runs in reverse). Rebuilt from state, never persisted.
		readonly List<Actor> shed = [];

		// Power freed at shed time. Gain() flips sign once the building is shed (PowerMultiplier enabled), so restore uses this.
		readonly Dictionary<Actor, int> shedGain = [];
		readonly Dictionary<Actor, int> lastToggleTick = [];
		readonly Dictionary<Actor, int> lastHp = [];
		readonly Dictionary<Actor, int> lastDamageTick = [];

		PowerManager playerPower;
		PlayerResources resources;
		int nextEvaluationTick;

		// Event cache: a recompute happens only when the power balance, the candidate count or a defence HP changed.
		int lastExcess;
		int lastCandidateCount = -1;

		// Prerequisite keep-one, rebuilt per recompute: prerequisites that queued items need, and powered providers per prerequisite.
		readonly HashSet<string> neededPrereqs = [];
		readonly Dictionary<string, int> poweredProviders = [];

		public PowerShedBotModule(Actor self, PowerShedBotModuleInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;

			var names = info.SupportTypes.Union(info.DefenceTypes).Union(info.UtilityTypes)
				.Union(info.ProductionTypes).Union(info.SuperweaponTypes).Union(info.PassiveTypes)
				.Union(info.TechTypes).ToFrozenSet();
			togglable = new ActorIndex.OwnerAndNamesAndTrait<ToggleConditionOnOrderInfo>(world, names, player);

			order = info.ClassOrder.Select(ParseClass).Where(c => c != null).Select(c => c.Value).ToArray();
		}

		public static ShedClass? ParseClass(string key)
		{
			switch (key.Trim())
			{
				case "support_idle": return ShedClass.SupportIdle;
				case "defence_idle": return ShedClass.DefenceIdle;
				case "production_idle": return ShedClass.ProductionIdle;
				case "production_busy_lowcash": return ShedClass.ProductionBusyLowCash;
				case "superweapon": return ShedClass.Superweapon;
				case "defence_armed": return ShedClass.DefenceArmed;
				case "passive_income": return ShedClass.PassiveIncome;
				case "tech_idle": return ShedClass.TechIdle;
				case "tech_busy": return ShedClass.TechBusy;
				default: return null;
			}
		}

		// Busy production only sheds while cash is below the ceiling (class production_busy_lowcash).
		public static bool CashGateOpen(int cash, int ceiling) => cash < ceiling;

		// A shed defence may be re-enabled only when the deficit it leaves can be covered by shedding classes 1-5.
		// excess = current power balance (negative = deficit); freed = power the defence drains; coverCapacity = what classes 1-5 can still shed.
		public static bool ShouldRestoreDefence(int excess, int freed, int coverCapacity) => excess - freed + coverCapacity >= 0;

		// Event cache trigger. A recompute also runs while anything is shed or the balance is negative: a shed blocked by hysteresis, the order cap or the cash gate must be retried without a new event.
		public static bool NeedsRecompute(bool damaged, bool excessChanged, bool countChanged, int shedCount, int excess) =>
			damaged || excessChanged || countChanged || shedCount > 0 || excess < 0;

		// Passive income earns nothing under a deficit: when the balance is still negative after classes 1-6, all passive income is shed as one block.
		public static bool PassiveBlockRequired(int excessAfterClasses1To6) => excessAfterClasses1To6 < 0;

		// Passive keep-one: poweredActiveHosts = the smallest count of powered hosts over the actor's active queue types (the actor included), 0 when it hosts none.
		// 1 = the actor is the last powered host of an active queue type. In a keep-one class it is deferred to the final pass, after the tech classes.
		public static bool KeepsLastActiveHost(ShedClass cls, int poweredActiveHosts) => KeepOneClass(cls) && poweredActiveHosts == 1;

		// One row of the pure shed selections. Passive: class PassiveIncome. Toggleable: CanToggle. Powered: not shed. Gain: read for passive, toggleable rows.
		// NeededProvided: the needed prerequisites the row provides (one entry per enabled ProvidesPrerequisite). ActiveQueueTypes: the active queue types it hosts.
		public readonly record struct ShedCandidate(bool Passive, bool Toggleable, bool Powered, int Gain, string[] NeededProvided, string[] ActiveQueueTypes);

		// Indices into the candidate rows. Excess is the balance after the selection.
		public sealed record ShedSelection(IReadOnlyList<int> Shed, IReadOnlyList<int> Deferred, int Excess);

		// The smallest count of powered rows hosting one of the active queue types row i hosts (0 when it hosts none). Row i counts itself while powered.
		static int PoweredActiveHostCount(IReadOnlyList<ShedCandidate> candidates, bool[] powered, int i)
		{
			var types = candidates[i].ActiveQueueTypes;
			if (types.Length == 0)
				return 0;

			var smallest = int.MaxValue;
			foreach (var type in types)
			{
				var count = 0;
				for (var j = 0; j < candidates.Count; j++)
					if (powered[j] && candidates[j].ActiveQueueTypes.Contains(type))
						count++;

				smallest = Math.Min(smallest, count);
			}

			return smallest;
		}

		// Protection is lazy, as in the live path: a row is protected when a needed prerequisite it provides has at most one powered provider left.
		// The counts are the live provider counts, decremented as rows are shed (SpendProviders), so the second of two providers is protected after the first goes.
		static Dictionary<string, int> CopyProviders(IReadOnlyDictionary<string, int> counts) =>
			counts == null ? new Dictionary<string, int>() : counts.ToDictionary(kv => kv.Key, kv => kv.Value);

		static bool ProtectedNow(ShedCandidate c, Dictionary<string, int> providers) =>
			c.NeededProvided.Any(p => ProvidersShedFromPool(providers.GetValueOrDefault(p), true) == 0);

		static void SpendProviders(ShedCandidate c, Dictionary<string, int> providers)
		{
			foreach (var p in c.NeededProvided)
				if (providers.ContainsKey(p))
					providers[p]--;
		}

		// Passive block (class PassiveIncome, under a deficit after classes 1-6): shed every powered, toggleable passive row in list order, except the
		// last powered host of an active queue type, which is deferred to the final pass. Cap exempt.
		public static ShedSelection SelectPassiveBlock(IReadOnlyList<ShedCandidate> candidates, int excess, IReadOnlyDictionary<string, int> providerCounts = null)
		{
			var shed = new List<int>();
			var deferred = new List<int>();
			if (!PassiveBlockRequired(excess))
				return new ShedSelection(shed, deferred, excess);

			var powered = candidates.Select(x => x.Powered).ToArray();
			var providers = CopyProviders(providerCounts);
			for (var i = 0; i < candidates.Count; i++)
			{
				var c = candidates[i];
				if (!c.Passive || !c.Toggleable || !powered[i] || c.Gain <= 0 || ProtectedNow(c, providers))
					continue;

				if (KeepsLastActiveHost(ShedClass.PassiveIncome, PoweredActiveHostCount(candidates, powered, i)))
				{
					deferred.Add(i);
					continue;
				}

				powered[i] = false;
				SpendProviders(c, providers);
				shed.Add(i);
				excess += c.Gain;
			}

			return new ShedSelection(shed, deferred, excess);
		}

		// Final pass: the deferred rows are shed last, in order, only while the balance is still negative and the budget allows.
		public static ShedSelection SelectDeferredShed(IReadOnlyList<ShedCandidate> candidates, IReadOnlyList<int> deferred, int excess, int budget, IReadOnlyDictionary<string, int> providerCounts = null)
		{
			var shed = new List<int>();
			var providers = CopyProviders(providerCounts);
			foreach (var i in deferred)
			{
				if (excess >= 0 || shed.Count >= budget)
					break;

				var c = candidates[i];
				if (!c.Powered || !c.Toggleable || c.Gain <= 0 || ProtectedNow(c, providers))
					continue;

				shed.Add(i);
				SpendProviders(c, providers);
				excess += c.Gain;
			}

			return new ShedSelection(shed, Array.Empty<int>(), excess);
		}

		// Prerequisite keep-one: how many of the powered providers of one prerequisite may be shed. While an active item needs the
		// prerequisite, the last powered provider is kept (returns powered - 1, never below 0). Otherwise all of them may go.
		public static int ProvidersShedFromPool(int powered, bool neededByActiveItem) => neededByActiveItem ? Math.Max(0, powered - 1) : powered;

		// Keep-one order: last powered host of an active queue type goes last; duplicate hosts go first; then highest gain.
		public static IEnumerable<T> SortKeepOne<T>(IEnumerable<T> items, Func<T, bool> lastActiveHost, Func<T, bool> duplicateHost, Func<T, int> gain) =>
			items.OrderBy(lastActiveHost).ThenByDescending(duplicateHost).ThenByDescending(gain);

		protected override void Created(Actor self)
		{
			playerPower = self.Owner.PlayerActor.TraitOrDefault<PowerManager>();
			resources = self.Owner.PlayerActor.TraitOrDefault<PlayerResources>();
		}

		void IBotTick.BotTick(IBot bot)
		{
			if (IsTraitDisabled || !Info.Enabled || playerPower == null || order.Length == 0)
				return;

			if (ablation.Off(player, AblationIds.PowerShed))
				return;

			var tick = world.WorldTick;
			if (tick < nextEvaluationTick)
				return;

			nextEvaluationTick = tick + Math.Max(1, Info.Interval);

			var candidates = togglable.Actors.Where(IsValid).ToList();
			var damaged = SampleDamage(candidates, tick);
			var excess = playerPower.ExcessPower;
			var changed = NeedsRecompute(damaged, excess != lastExcess, candidates.Count != lastCandidateCount, shed.Count, excess);
			lastExcess = excess;
			lastCandidateCount = candidates.Count;

			var cash = resources != null ? resources.Cash : 0;
			var toggles = new List<Actor>();

			// The wake check runs every evaluation over the shed defences only (a small set), even when nothing else changed.
			if (!changed)
			{
				WakeShedDefences(candidates, tick, toggles, ref excess, cash);
				if (toggles.Count > 0)
					bot.QueueOrder(new Order(Info.PowerDownOrder, null, false, groupedActors: toggles.ToArray()));

				return;
			}

			Reconcile(candidates);
			RebuildPrerequisites();

			// 1. Re-enable shed defences under threat, only when classes 1-5 can cover the deficit left.
			WakeShedDefences(candidates, tick, toggles, ref excess, cash);

			// 2. Surplus: re-enable in reverse shed order while the surplus covers the freed power.
			for (var i = shed.Count - 1; i >= 0 && excess > 0 && toggles.Count < Info.MaxOrdersPerEvaluation; i--)
			{
				var a = shed[i];
				if (CanToggle(a, tick) && excess >= shedGain.GetValueOrDefault(a))
					Restore(a, tick, toggles, ref excess, i);
			}

			// 3. Deficit: shed the minimum set, class by class.
			if (excess < 0)
			{
				var deferred = new List<int>();
				foreach (var cls in order)
				{
					// Stops at the balance or the order cap. A cap hit inside classes 1-6 also skips the passive block (it runs after classes 1-6 only).
					if (excess >= 0 || toggles.Count >= Info.MaxOrdersPerEvaluation)
						break;

					if (cls == ShedClass.PassiveIncome && PassiveBlockRequired(excess))
					{
						// Passive income earns nothing under a deficit: shed every passive building as one block (cap exempt).
						// Keep-one (SelectPassiveBlock): the last powered host of an active queue type is deferred to the final pass (after the tech classes).
						var rows = DescribeCandidates(candidates, tick);
						var selection = SelectPassiveBlock(rows, excess, poweredProviders);
						foreach (var i in selection.Shed)
							ShedActor(candidates[i], rows[i].Gain, tick, toggles);

						deferred.AddRange(selection.Deferred);
						excess = selection.Excess;
						continue;
					}

					var batch = candidates
						.Where(a => !shed.Contains(a) && CanToggle(a, tick) && Member(cls, a) && Eligible(cls, a, cash, tick))
						.Select(a => (Actor: a, Gain: Gain(a)))
						.Where(x => x.Gain > 0)
						.ToList();

					var ordered = OrderBatch(cls, candidates, batch);

					foreach (var x in ordered)
					{
						if (excess >= 0 || toggles.Count >= Info.MaxOrdersPerEvaluation)
							break;

						// The last powered provider of a prerequisite an active item needs is protected until the tech classes.
						if (ProtectedUntilTech(cls) && Protected(x.Actor))
							continue;

						shed.Add(x.Actor);
						shedGain[x.Actor] = x.Gain;
						ProviderShed(x.Actor);
						lastToggleTick[x.Actor] = tick;
						toggles.Add(x.Actor);
						excess += x.Gain;
					}
				}

				// Final pass: deferred last powered hosts are shed last, and only while the deficit remains after the tech classes.
				if (deferred.Count > 0)
				{
					var rows = DescribeCandidates(candidates, tick);
					var finalPass = SelectDeferredShed(rows, deferred, excess, Info.MaxOrdersPerEvaluation - toggles.Count, poweredProviders);
					foreach (var i in finalPass.Shed)
						ShedActor(candidates[i], rows[i].Gain, tick, toggles);

					excess = finalPass.Excess;
				}
			}

			if (toggles.Count > 0)
				bot.QueueOrder(new Order(Info.PowerDownOrder, null, false, groupedActors: toggles.ToArray()));
		}

		// Wake check over the shed defences only: a VISIBLE enemy inside range + margin, or recent damage. Re-enable only when classes 1-5 can cover the deficit left.
		void WakeShedDefences(List<Actor> candidates, int tick, List<Actor> toggles, ref int excess, int cash)
		{
			PruneDead();
			for (var i = shed.Count - 1; i >= 0; i--)
			{
				var a = shed[i];
				// A wake under threat bypasses the 75-tick hysteresis (restore only). Re-shedding still waits for it, so there is no fast cycle.
				if (!IsDefence(a))
					continue;

				if (!EnemyVisibleWithin(a, RangeOf(a) + WDist.FromCells(Info.DefenceRangeMarginCells)) && !RecentlyDamaged(a, tick))
					continue;

				if (ShouldRestoreDefence(excess, shedGain.GetValueOrDefault(a), CoverCapacity(candidates, cash)))
					Restore(a, tick, toggles, ref excess, i);
			}
		}

		public static bool KeepOneClass(ShedClass cls)
		{
			return cls == ShedClass.TechIdle || cls == ShedClass.TechBusy || cls == ShedClass.ProductionBusyLowCash || cls == ShedClass.PassiveIncome;
		}

		// Prerequisite providers stay protected in every class before the tech classes (ruling: protected until the tech classes).
		public static bool ProtectedUntilTech(ShedClass cls) => cls != ShedClass.TechIdle && cls != ShedClass.TechBusy;

		// Duplicate hosts go first (queue-type duplicates and prerequisite-provider duplicates). In the keep-one classes the last
		// powered host of an active queue type, and the last provider of a needed prerequisite, go last.
		List<(Actor Actor, int Gain)> OrderBatch(ShedClass cls, List<Actor> candidates, List<(Actor Actor, int Gain)> batch)
		{
			var keepOne = KeepOneClass(cls);
			var hosts = new Dictionary<string, int>();
			var active = new Dictionary<string, int>();
			foreach (var h in candidates.Where(a => !shed.Contains(a) && Member(cls, a)))
			{
				foreach (var t in QueueTypes(h))
					hosts[t] = hosts.GetValueOrDefault(t) + 1;

				foreach (var t in ActiveQueueTypes(h))
					active[t] = active.GetValueOrDefault(t) + 1;
			}

			return SortKeepOne(batch,
				x => keepOne && (ActiveQueueTypes(x.Actor).Any(t => active.GetValueOrDefault(t) == 1) || Protected(x.Actor)),
				x => QueueTypes(x.Actor).Any(t => hosts.GetValueOrDefault(t) > 1) || DuplicateProvider(x.Actor),
				x => x.Gain).ToList();
		}

		// Prerequisites that queued items need (Buildable.Prerequisites of every item in every own production, research, upgrade or add-on queue),
		// and the powered providers per prerequisite (own ProvidesPrerequisite traits on buildings that are not shed).
		void RebuildPrerequisites()
		{
			neededPrereqs.Clear();
			poweredProviders.Clear();

			foreach (var pair in world.ActorsWithTrait<ProductionQueue>())
			{
				if (pair.Actor.Owner != player)
					continue;

				foreach (var item in pair.Trait.AllQueued())
				{
					if (!world.Map.Rules.Actors.TryGetValue(item.Item, out var info))
						continue;

					var buildable = info.TraitInfoOrDefault<BuildableInfo>();
					if (buildable == null)
						continue;

					foreach (var p in buildable.Prerequisites)
					{
						if (!string.IsNullOrEmpty(p) && p[0] != '~' && p[0] != '!')
							neededPrereqs.Add(p);
					}
				}
			}

			foreach (var pair in world.ActorsWithTrait<ProvidesPrerequisite>())
			{
				if (pair.Actor.Owner != player || pair.Trait.IsTraitDisabled || shed.Contains(pair.Actor))
					continue;

				var prereq = pair.Trait.Info.Prerequisite;
				if (!string.IsNullOrEmpty(prereq))
					poweredProviders[prereq] = poweredProviders.GetValueOrDefault(prereq) + 1;
			}
		}

		// True when the actor is the last powered provider of a prerequisite an active item needs.
		bool Protected(Actor a)
		{
			return a.TraitsImplementing<ProvidesPrerequisite>().Any(p => !p.IsTraitDisabled && neededPrereqs.Contains(p.Info.Prerequisite)
				&& ProvidersShedFromPool(poweredProviders.GetValueOrDefault(p.Info.Prerequisite), true) == 0);
		}

		// A ProvidesPrerequisite with no prerequisite name provides nothing the shed counts (the census skips it): every counter below
		// uses the same test, so a null or empty name can never reach a Dictionary key (ArgumentNullException on the restore path).
		static bool CountsAsProvider(ProvidesPrerequisite p) => !p.IsTraitDisabled && !string.IsNullOrEmpty(p.Info.Prerequisite);

		bool DuplicateProvider(Actor a)
		{
			return a.TraitsImplementing<ProvidesPrerequisite>().Any(p => CountsAsProvider(p) && poweredProviders.GetValueOrDefault(p.Info.Prerequisite) > 1);
		}

		void ProviderShed(Actor a)
		{
			foreach (var p in a.TraitsImplementing<ProvidesPrerequisite>().Where(p => CountsAsProvider(p) && poweredProviders.ContainsKey(p.Info.Prerequisite)))
				poweredProviders[p.Info.Prerequisite]--;
		}

		void ProviderRestored(Actor a)
		{
			foreach (var p in a.TraitsImplementing<ProvidesPrerequisite>().Where(CountsAsProvider))
				poweredProviders[p.Info.Prerequisite] = poweredProviders.GetValueOrDefault(p.Info.Prerequisite) + 1;
		}

		static IEnumerable<string> QueueTypes(Actor a) =>
			a.TraitsImplementing<ProductionQueue>().Select(q => q.Info.Type ?? string.Empty).Distinct();

		static IEnumerable<string> ActiveQueueTypes(Actor a) =>
			a.TraitsImplementing<ProductionQueue>().Where(q => q.CurrentItem() != null).Select(q => q.Info.Type ?? string.Empty).Distinct();

		// Candidate rows for the pure selections, in candidate-list order. Powered = not shed now. Gain is read only for passive, toggleable rows.
		ShedCandidate[] DescribeCandidates(List<Actor> candidates, int tick)
		{
			return candidates.Select(a =>
			{
				var passive = Member(ShedClass.PassiveIncome, a);
				var toggleable = CanToggle(a, tick);
				var read = passive && toggleable;
				return new ShedCandidate(passive, toggleable, !shed.Contains(a), read ? Gain(a) : 0, NeededProvided(a), ActiveQueueTypes(a).ToArray());
			}).ToArray();
		}

		// The needed prerequisites an actor provides: one entry per enabled ProvidesPrerequisite trait, the same count RebuildPrerequisites keeps.
		string[] NeededProvided(Actor a)
		{
			return a.TraitsImplementing<ProvidesPrerequisite>()
				.Where(p => !p.IsTraitDisabled && neededPrereqs.Contains(p.Info.Prerequisite))
				.Select(p => p.Info.Prerequisite).ToArray();
		}

		void ShedActor(Actor a, int gain, int tick, List<Actor> toggles)
		{
			shed.Add(a);
			shedGain[a] = gain;
			ProviderShed(a);
			lastToggleTick[a] = tick;
			toggles.Add(a);
		}

		// Drops dead or gone actors from the shed set, so a wake never orders a dead defence.
		void PruneDead()
		{
			shed.RemoveAll(a => !IsValid(a));
			foreach (var dead in shedGain.Keys.Where(a => !shed.Contains(a)).ToList())
				shedGain.Remove(dead);
		}

		// Rebuild the shed set from state: a candidate with negative Gain() is powered down, so it is shed with gain -Gain().
		// Nothing is persisted; this also adopts buildings left powered down by a save or load.
		void Reconcile(List<Actor> candidates)
		{
			shed.RemoveAll(a => !IsValid(a) || Gain(a) >= 0);
			foreach (var dead in shedGain.Keys.Where(a => !shed.Contains(a)).ToList())
				shedGain.Remove(dead);

			foreach (var a in candidates)
			{
				if (shed.Contains(a) || !ClassOf(a))
					continue;

				var g = Gain(a);
				if (g < 0)
				{
					shed.Add(a);
					shedGain[a] = -g;
				}
			}
		}

		bool ClassOf(Actor a)
		{
			return Info.SupportTypes.Contains(a.Info.Name) || Info.DefenceTypes.Contains(a.Info.Name) || Info.UtilityTypes.Contains(a.Info.Name)
				|| Info.ProductionTypes.Contains(a.Info.Name) || Info.SuperweaponTypes.Contains(a.Info.Name)
				|| Info.PassiveTypes.Contains(a.Info.Name) || Info.TechTypes.Contains(a.Info.Name);
		}

		int CoverCapacity(List<Actor> candidates, int cash)
		{
			var total = 0;
			foreach (var cls in CoverClasses)
			{
				if (!order.Contains(cls))
					continue;

				foreach (var a in candidates)
				{
					if (shed.Contains(a) || !Member(cls, a) || !Eligible(cls, a, cash, world.WorldTick))
						continue;

					var g = Gain(a);
					if (g > 0)
						total += g;
				}
			}

			return total;
		}

		void Restore(Actor a, int tick, List<Actor> toggles, ref int excess, int index)
		{
			var freed = shedGain.GetValueOrDefault(a);
			shed.RemoveAt(index);
			shedGain.Remove(a);
			ProviderRestored(a);
			lastToggleTick[a] = tick;
			toggles.Add(a);
			excess -= freed;
		}

		bool CanToggle(Actor a, int tick)
		{
			return !lastToggleTick.TryGetValue(a, out var last) || tick - last >= Info.ToggleHysteresisTicks;
		}

		bool IsValid(Actor a)
		{
			return a != null && !a.IsDead && a.IsInWorld && a.Owner == player;
		}

		// Power a toggle-off frees. Positive = consumer that is on; negative = consumer that is already powered down.
		// Plants give 0 or less for a plant and are never shed (they are not in any class list either).
		static int Gain(Actor a)
		{
			var power = a.TraitsImplementing<Power>().Where(t => !t.IsTraitDisabled).Sum(t => t.Info.Amount);
			if (power == 0)
				return 0;

			var mul = a.TraitsImplementing<PowerMultiplier>().ToArray();
			var change = power * (mul.Sum(p => p.Info.Modifier) - 100) / 100;
			if (Array.Exists(mul, t => !t.IsTraitDisabled))
				change = -change;

			return change;
		}

		bool IsDefence(Actor a)
		{
			return Info.DefenceTypes.Contains(a.Info.Name) || Info.UtilityTypes.Contains(a.Info.Name);
		}

		bool Member(ShedClass cls, Actor a)
		{
			var name = a.Info.Name;
			switch (cls)
			{
				case ShedClass.SupportIdle: return Info.SupportTypes.Contains(name);
				case ShedClass.DefenceIdle: return Info.DefenceTypes.Contains(name) || Info.UtilityTypes.Contains(name);
				case ShedClass.DefenceArmed: return Info.DefenceTypes.Contains(name);
				case ShedClass.ProductionIdle:
				case ShedClass.ProductionBusyLowCash: return Info.ProductionTypes.Contains(name);
				case ShedClass.Superweapon: return Info.SuperweaponTypes.Contains(name);
				case ShedClass.PassiveIncome: return Info.PassiveTypes.Contains(name);
				case ShedClass.TechIdle:
				case ShedClass.TechBusy: return Info.TechTypes.Contains(name);
				default: return false;
			}
		}

		bool Eligible(ShedClass cls, Actor a, int cash, int tick)
		{
			switch (cls)
			{
				case ShedClass.SupportIdle:
					return !RepairBusy(a);
				case ShedClass.DefenceIdle:
					if (Info.UtilityTypes.Contains(a.Info.Name))
						return !StealthBusy(a);

					return !EnemyVisibleWithin(a, RangeOf(a) + WDist.FromCells(Info.DefenceRangeMarginCells)) && !RecentlyDamaged(a, tick);
				case ShedClass.ProductionIdle:
				case ShedClass.TechIdle:
					return QueueIdle(a);
				case ShedClass.ProductionBusyLowCash:
					return !QueueIdle(a) && CashGateOpen(cash, Info.BusyProductionCashCeiling);
				case ShedClass.Superweapon:
				case ShedClass.PassiveIncome:
					return true;
				case ShedClass.DefenceArmed:
					return EnemyVisibleWithin(a, RangeOf(a));
				case ShedClass.TechBusy:
					return !QueueIdle(a);
				default:
					return false;
			}
		}

		static bool QueueIdle(Actor a)
		{
			return a.TraitsImplementing<ProductionQueue>().All(q => q.CurrentItem() == null);
		}

		// A pad or depot is busy while an own damaged non-building unit is within reach.
		bool RepairBusy(Actor a)
		{
			var reach = WDist.FromCells(Info.RepairReachCells);
			return world.FindActorsInCircle(a.CenterPosition, reach).Any(u =>
				u != a && u.Owner == player && !u.Info.HasTraitInfo<BuildingInfo>() &&
				u.TraitOrDefault<Health>() is { } h && h.HP < h.MaxHP);
		}

		// A detector or generator stays on while a visible enemy stealth unit is within the watch radius.
		bool StealthBusy(Actor a)
		{
			var watch = WDist.FromCells(Info.StealthWatchCells);
			return world.FindActorsInCircle(a.CenterPosition, watch).Any(e =>
				IsEnemy(e) && e.CanBeViewedByPlayer(player) && e.TraitOrDefault<Cloak>() != null);
		}

		bool EnemyVisibleWithin(Actor a, WDist radius)
		{
			return world.FindActorsInCircle(a.CenterPosition, radius).Any(e => IsEnemy(e) && e.CanBeViewedByPlayer(player));
		}

		bool IsEnemy(Actor e)
		{
			return e.Owner != null && e.Owner != player && player.RelationshipWith(e.Owner) == PlayerRelationship.Enemy;
		}

		static WDist RangeOf(Actor a)
		{
			var max = 0;
			foreach (var arm in a.TraitsImplementing<Armament>())
				max = Math.Max(max, arm.MaxRange().Length);

			return new WDist(max);
		}

		// Samples defence HP; a drop since the last sample is damage at this tick. Returns true if any defence was damaged.
		bool SampleDamage(List<Actor> candidates, int tick)
		{
			var any = false;
			foreach (var a in candidates)
			{
				if (!IsDefence(a))
					continue;

				var h = a.TraitOrDefault<Health>();
				if (h == null)
					continue;

				if (lastHp.TryGetValue(a, out var prev) && h.HP < prev)
				{
					lastDamageTick[a] = tick;
					any = true;
				}

				lastHp[a] = h.HP;
			}

			return any;
		}

		bool RecentlyDamaged(Actor a, int tick)
		{
			return lastDamageTick.TryGetValue(a, out var t) && tick - t < Info.DefenceDamageWindowTicks;
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			togglable.Dispose();
		}
	}
}
