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
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	[TraitLocation(SystemActors.Player)]
	[Desc("The merged unit/target roles system (AI_ARCHITECTURE.md §12.4, CA-3, DESIGN §19.3):",
		"each actor's role set = its declared BotRoles entries + this player's BotRoleSets",
		"derivations + the statistical classifier below for whatever those leave unroled.",
		"Served to the CA bot modules through IBotUnitRoles; with no enabled provider every",
		"consumer stays inert, which is how `classic` keeps upstream behaviour verbatim.")]
	public class BotUnitRolesInfo : ConditionalTraitInfo
	{
		[Desc("TEMPLATE-ROLES-01 item 1 (switch tech_by_requirement, default off): the tech role is the TECH-DEF-01 definition (a research host that a non-building buildable requires), "
			+ "or a declared BotRoles: tech. Off = the old name test: the granted prerequisite's name carries \"tech\".")]
		public readonly bool TechByRequirement = false;

		public override object Create(ActorInitializer init) { return new BotUnitRoles(this); }

		// role -> member actor names (resolved once per ruleset).
		public IReadOnlyDictionary<string, HashSet<string>> RoleMembers { get; private set; } =
			new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

		// actor name -> roles.
		public IReadOnlyDictionary<string, HashSet<string>> ActorRoles { get; private set; } =
			new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

		// TEMPLATE-ROLES-01 arm-all (row tech_by_requirement): both tech maps are built at load through one merge. ByName is the name test: with the switch off it is
		// the map this trait always built. ByRequirement is the TECH-DEF-01 host test, built only when the switch is armed. The provider reads ByRequirement unless the
		// tr_tech_req ablation is on for its owner (the off path is ByName).
		public sealed class RoleMapSet
		{
			public RoleMapSet(IReadOnlyDictionary<string, HashSet<string>> actorRoles, IReadOnlyDictionary<string, HashSet<string>> roleMembers)
			{
				ActorRoles = actorRoles;
				RoleMembers = roleMembers;
			}

			public IReadOnlyDictionary<string, HashSet<string>> ActorRoles { get; }
			public IReadOnlyDictionary<string, HashSet<string>> RoleMembers { get; }
		}

		public RoleMapSet ByName { get; private set; }
		public RoleMapSet ByRequirement { get; private set; }

		public override void RulesetLoaded(Ruleset rules, ActorInfo info)
		{
			base.RulesetLoaded(rules, info);

			ByName = MapSet(rules, info, false);
			ByRequirement = TechByRequirement ? MapSet(rules, info, true) : ByName;
			var active = TechByRequirement ? ByRequirement : ByName;
			ActorRoles = active.ActorRoles;
			RoleMembers = active.RoleMembers;

		}

		RoleMapSet MapSet(Ruleset rules, ActorInfo info, bool byRequirement)
		{
			var actorRoles = MergeActorRoles(rules, info, byRequirement);
			return new RoleMapSet(actorRoles, MembersOf(actorRoles));
		}

		Dictionary<string, HashSet<string>> MergeActorRoles(Ruleset rules, ActorInfo info, bool byRequirement)
		{
			var actorRoles = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
			void Add(string name, string role)
			{
				if (!actorRoles.TryGetValue(name, out var set))
					actorRoles[name] = set = new HashSet<string>(StringComparer.Ordinal);
				set.Add(role);
			}

			// Declared + derived roles first: the same ComputeMembers pass the Player's
			// BotRoleSets runs (the derivation predicates are written once, there).
			var sets = info.TraitInfos<BotRoleSetsInfo>().ToList();
			if (sets.Count > 0)
			{
				foreach (var roleSets in sets)
					foreach (var (role, names) in roleSets.ComputeMembers(rules, info))
						foreach (var name in names)
							Add(name, role);
			}
			else
			{
				// No BotRoleSets on this actor: declared BotRoles entries still count.
				foreach (var a in rules.Actors.Values.Where(a => !a.Name.StartsWith('^')))
					foreach (var role in a.TraitInfoOrDefault<BotRolesInfo>()?.Roles ?? FrozenSet<string>.Empty)
						Add(a.Name, role);
			}

			// Statistics fill gaps: the classifier only claims actors the yaml system left
			// unroled — a declared `firesupport`/`guerrilla` stays authoritative over a
			// statistical `frontline` (yaml first, statistics fill gaps). A declared `tech` stays too.
			var statistics = BotUnitRoles.BuildRoleMap(rules, byRequirement);
			foreach (var kv in statistics)
			{
				if (kv.Value.Count == 0)
					continue;

				if (!actorRoles.TryGetValue(kv.Key, out var existing) || existing.Count == 0)
					actorRoles[kv.Key] = kv.Value;
			}

			return actorRoles;
		}

		static Dictionary<string, HashSet<string>> MembersOf(IReadOnlyDictionary<string, HashSet<string>> actorRoles)
		{
			var members = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
			foreach (var kv in actorRoles)
				foreach (var role in kv.Value)
				{
					if (!members.TryGetValue(role, out var set))
						members[role] = set = new HashSet<string>(StringComparer.Ordinal);
					set.Add(kv.Key);
				}
			return members;
		}
	}

	public class BotUnitRoles : ConditionalTrait<BotUnitRolesInfo>, IBotUnitRoles
	{
		// A weapon counts toward an anti-* role when it deals at least this much
		// (percent) against the armor class and more than against the other class.
		const int SpecializedVersus = 110;

		static readonly BitSet<TargetableType> AirTargets = new("Air");
		static readonly BitSet<TargetableType> GroundTargets = new("Ground");
		static readonly BitSet<TargetableType> HealRepairTargets = new("Heal", "Repair");
		static readonly BitSet<TargetableType> InfantryTargets = new("Infantry");
		static readonly BitSet<TargetableType> VehicleTargets = new("Vehicle", "Ship", "Structure");

		public BotUnitRoles(BotUnitRolesInfo info) : base(info) { }

		// TEMPLATE-ROLES-01 arm-all: the tech tag reads the host map when the switch is armed on this instance, unless the tr_tech_req ablation is on
		// for this owner. Before the owner is known (not yet Created) the switch alone decides.
		AblationLatch ablateTechRequirement;
		Player owner;

		protected override void Created(Actor self)
		{
			base.Created(self);
			owner = self.Owner;

			// F5: the log shows the map this owner actually reads (the ablation decides), not the armed flag alone.
			if (!BotRoleLog.Enabled)
				return;

			var active = TechOn ? Info.ByRequirement : Info.ByName;
			Log.AddChannel("bot-roles", "bot-roles.log");
			foreach (var role in active.RoleMembers.Keys.OrderBy(r => r, StringComparer.Ordinal))
				Log.Write("bot-roles",
					$"{self.Owner.InternalName} BotUnitRoles role `{role}` (tech map: {(TechOn ? "by-requirement" : "by-name")}): {active.RoleMembers[role].Count} members: {string.Join(", ", active.RoleMembers[role].OrderBy(m => m, StringComparer.Ordinal))}");

			// QUEUE-CAT-01 (TEMPLATE-ROLES item 2): the queue categories the unit builder derives; a tied queue is written with its counts. Reached only
			// when BotRoleLog.Enabled (the early return above). Moved from RulesetLoaded so it is written from the owner's Created.
			foreach (var line in QueueMembershipsCA.LogLines(self.World.Map.Rules))
				Log.Write("bot-roles", line);
		}

		bool TechOn => Info.TechByRequirement && (owner == null || !ablateTechRequirement.Off(owner, AblationIds.TechByRequirement));

		public IReadOnlyDictionary<string, HashSet<string>> RoleMembers => (TechOn ? Info.ByRequirement : Info.ByName).RoleMembers;
		public IReadOnlyDictionary<string, HashSet<string>> ActorRoles => (TechOn ? Info.ByRequirement : Info.ByName).ActorRoles;

		public string PrimaryRoleOf(string actorName) =>
			ActorRoles.TryGetValue(actorName, out var roles) ? PrimaryRole(roles) : null;

		// The single role a unit counts toward for composition accounting: first match in
		// PrimaryRoleOrder, so specialists claim before `frontline` keeps the tank mass.
		public static string PrimaryRole(IReadOnlySet<string> roles)
		{
			if (roles == null)
				return null;

			foreach (var role in BotUnitRole.PrimaryRoleOrder)
				if (roles.Contains(role))
					return role;

			return null;
		}

		// The per-actor facts the statistical classifier reads — public so the merged
		// map and the unit tests share one contract. Collect() fills it from the ruleset.
		public sealed class RoleFacts
		{
			public bool Mobile, Aircraft, Building, Attacks, Cargo, Reveals, Repairs;
			public int Health, Speed, Cost;
			public int MaxRange;
			public bool CanHitAir, CanHitGround, CanHeal;
			public int VersusInfantry, VersusVehicle;
			public bool VTOL;
			public int PowerAmount;
			public bool HitsInfantryType, CantHitInfantry, HitsVehicleType, CantHitVehicle;
			public bool GivesTech;
		}

		// The statistical classifier (CA-3): ruleset facts -> roles for one actor.
		// Pure — the unit tests drive it with synthetic RoleFacts.
		public static HashSet<string> ClassifyRoles(RoleFacts f, int hpCut, int speedCut, int costCut)
		{
			var set = new HashSet<string>(StringComparer.Ordinal);

			if (f.Building)
			{
				if (f.PowerAmount > 0)
					set.Add(BotUnitRole.Power);
				if (f.Attacks)
					set.Add(BotUnitRole.Defence);
				if (f.GivesTech)
					set.Add(BotUnitRole.Tech);
				return set;
			}

			if (!f.Mobile && !f.Aircraft)
				return set;

			if (f.Cargo)
				set.Add(f.Aircraft ? BotUnitRole.AirTransport : BotUnitRole.Transport);

			if (f.Repairs || f.CanHeal)
				set.Add(BotUnitRole.Support);

			if (!f.Attacks)
			{
				if (f.Mobile && f.Reveals && f.Speed >= speedCut && f.Cost <= costCut)
					set.Add(BotUnitRole.Scout);
				return set;
			}

			if (f.Aircraft)
			{
				if (f.VTOL && f.CanHitGround)
					set.Add(BotUnitRole.Gunship);
				if (f.CanHitAir)
					set.Add(BotUnitRole.Fighter);
				if (!f.VTOL && !f.CanHitAir && f.CanHitGround)
					set.Add(BotUnitRole.Bomber);
				return set;
			}

			// Mobile ground combat from here on.
			var ground = f.Mobile && !f.Aircraft;
			if (!ground)
				return set;

			if (f.MaxRange >= BotTargetTags.ArtilleryMinRange)
				set.Add(BotUnitRole.Artillery);
			if (f.CanHitAir)
				set.Add(BotUnitRole.AntiAir);
			if (f.Health >= hpCut && f.MaxRange < BotTargetTags.ArtilleryMinRange)
				set.Add(BotUnitRole.Frontline);
			else if (f.Speed >= speedCut)
				set.Add(BotUnitRole.Skirmisher);
			if (f.Reveals && f.Speed >= speedCut && f.Cost <= costCut)
				set.Add(BotUnitRole.Scout);

			// Anti-* specialisations, two complementary signals:
			// (a) the pooled Versus profile (fires where armour classes differ per unit class);
			// (b) explicit type targeting — a weapon that declares Infantry but not Vehicle is
			//     anti-infantry, and `InvalidTargets: Infantry` marks an anti-armour weapon.
			// Shared armour ladders can leave (a) empty without making (b) wrong.
			if (f.VersusInfantry >= SpecializedVersus && f.VersusInfantry > f.VersusVehicle
				|| f.HitsInfantryType && (f.CantHitVehicle || !f.HitsVehicleType))
				set.Add(BotUnitRole.AntiInfantry);
			if (f.VersusVehicle >= SpecializedVersus && f.VersusVehicle > f.VersusInfantry
				|| f.HitsVehicleType && (f.CantHitInfantry || !f.HitsInfantryType))
				set.Add(BotUnitRole.AntiArmour);

			return set;
		}

		public static IReadOnlyDictionary<string, HashSet<string>> BuildRoleMap(Ruleset rules, bool techByRequirement = false)
		{
			var actors = rules.Actors.Values
				.Where(a => !a.Name.StartsWith('^'))
				.ToList();

			// Armour classes are pooled from the production-queue categories:
			// what "infantry" or "vehicle" means is read out of the ruleset, never typed.
			var infantryArmors = ArmorsOfQueue(actors, "Infantry");
			var vehicleArmors = ArmorsOfQueue(actors, "Vehicle");

			// TECH-DEF-01: the tech hosts of this ruleset. By requirement: the host definition (TechGateCounts). By name: the name test, unchanged.
			var techHosts = techByRequirement
				? TechGateCounts(rules).Keys.ToFrozenSet(StringComparer.Ordinal)
				: actors.Where(a => a.TraitInfos<ProvidesPrerequisiteInfo>().Any(p => GrantsTech(p.Prerequisite ?? a.Name))).Select(a => a.Name).ToFrozenSet(StringComparer.Ordinal);
			var facts = actors.ToDictionary(a => a.Name, a => Collect(a, rules, infantryArmors, vehicleArmors, techHosts.Contains(a.Name)), StringComparer.Ordinal);

			// Faction-independent percentile bands over the mobile combat pool.
			var mobileCombat = facts.Values.Where(f => f.Mobile && f.Attacks && !f.Aircraft && !f.Building).ToList();
			var hpCut = Percentile(mobileCombat.Select(f => f.Health), 60);
			var speedCut = Percentile(mobileCombat.Select(f => f.Speed), 75);
			var costCut = Percentile(mobileCombat.Select(f => f.Cost), 50);

			var roles = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
			foreach (var a in actors)
				roles[a.Name] = ClassifyRoles(facts[a.Name], hpCut, speedCut, costCut);

			return roles;
		}

		// The three specialties of a static defence (AntiInfantry / AntiArmour / AntiAir) from the SAME classifier: a
		// building's own role set only says `defence`, so each attacking building is run through ClassifyRoles as a
		// mobile ground combatant (same RoleFacts, same Versus / target-type predicates; the percentile cuts only
		// feed frontline / skirmisher / scout, which are discarded here). Used by DefenseCoveragePlanner.
		public static IReadOnlyDictionary<string, HashSet<string>> BuildDefenceSpecialties(Ruleset rules)
		{
			var actors = rules.Actors.Values.Where(a => !a.Name.StartsWith('^')).ToList();
			var infantryArmors = ArmorsOfQueue(actors, "Infantry");
			var vehicleArmors = ArmorsOfQueue(actors, "Vehicle");

			var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
			foreach (var a in actors.Where(a => a.HasTraitInfo<BuildingInfo>() && a.HasTraitInfo<AttackBaseInfo>()))
			{
				var f = Collect(a, rules, infantryArmors, vehicleArmors, false);
				f.Building = false;
				f.Mobile = true;
				var roles = ClassifyRoles(f, int.MaxValue, int.MaxValue, 0);
				roles.IntersectWith(new[] { BotUnitRole.AntiInfantry, BotUnitRole.AntiArmour, BotUnitRole.AntiAir });
				result[a.Name] = roles;
			}

			return result;
		}

		static HashSet<string> ArmorsOfQueue(List<ActorInfo> actors, string queue)
		{
			var set = new HashSet<string>(StringComparer.Ordinal);
			foreach (var a in actors)
			{
				if (!a.TraitInfos<BuildableInfo>().Any(b => b.Queue != null &&
					b.Queue.Any(q => q.StartsWith(queue, StringComparison.OrdinalIgnoreCase))))
					continue;

				var armor = a.TraitInfos<ArmorInfo>().FirstOrDefault(x => x.InstanceName == null)?.Type;
				if (armor != null)
					set.Add(armor);
			}

			return set;
		}

		// A building earns the `tech` target tag when it is a tech host (TECH-DEF-01, TechGateCounts; the declared BotRoles: tech path is merged separately).
		// With tech_by_requirement off, the name test as before: a granted prerequisite whose name carries "tech". An unset Prerequisite defaults to the
		// actor's own name, like the trait does.
		// The prerequisites a buildable requires, as plain names. A '!' entry is a condition, not a requirement, so it is dropped. A '~' entry is hidden
		// but STILL required (Orchestrator 12-13), so its name is kept without the marker.
		public static FrozenSet<string> RequiredPrerequisiteNames(IEnumerable<string> prerequisites) =>
			prerequisites.Where(p => !string.IsNullOrEmpty(p) && p[0] != '!')
				.Select(p => p[0] == '~' ? p[1..] : p)
				.Where(p => p.Length > 0)
				.ToFrozenSet(StringComparer.Ordinal);

		// The name test for one granted prerequisite (tech_by_requirement off). Pure.
		public static bool GrantsTech(string grantedName) =>
			grantedName.IndexOf("tech", StringComparison.OrdinalIgnoreCase) >= 0;

		// TECH-DEF-01 (Fable design 01, Orchestrator 12-13): a tech host is a building that (H) hosts research and (G) is required by a non-building buildable
		// through a prerequisite it grants. H: it has a Production trait and EVERY queue type it produces is category Upgrade (QueueCategoryCA). A host with no
		// produced queue fails H (fail closed), and so does a queue that no buildable lists (it has no category). G: at least one non-building buildable
		// requires a name it grants. Direct edges only: no height, no component pass, so cycles and load order cannot change the answer. A building that
		// declares the tech role is tech through the BotRoles merge, not here. Pure over plain data, so the fixtures need no ruleset.
		//   buildings: every building name.   grants: building -> the prerequisite names it grants.
		//   producedQueues: building -> the queue types it produces (only a building with a Production trait has an entry).
		//   unitRequirements: every buildable -> the prerequisite names it requires (buildings are filtered out in the body).   categories: queue type -> QueueCategoryCA category.
		// Returns the gate count for each tech host: the number of distinct non-building buildables that require one of its granted names. A within-faction
		// weight (battle lab above radar). Never compare it across factions, and no tier cut is applied to it.
		public static IReadOnlyDictionary<string, int> TechGateCounts(IEnumerable<string> buildings,
			IReadOnlyDictionary<string, string[]> grants, IReadOnlyDictionary<string, string[]> producedQueues,
			IReadOnlyDictionary<string, string[]> unitRequirements, IReadOnlyDictionary<string, QueueCategoryCA.Category> categories)
		{
			// The non-building filter lives here: a building that requires a granted name is not a requirer, so the caller may pass every buildable's requirements.
			var buildingNames = new HashSet<string>(buildings, StringComparer.Ordinal);
			var requirersByName = new Dictionary<string, List<string>>(StringComparer.Ordinal);
			foreach (var kv in unitRequirements)
				if (!buildingNames.Contains(kv.Key))
					foreach (var name in kv.Value)
						AddTo(requirersByName, name, kv.Key);

			var gates = new Dictionary<string, int>(StringComparer.Ordinal);
			foreach (var building in buildingNames)
			{
				if (!producedQueues.TryGetValue(building, out var queues) || !IsResearchHost(queues, categories))
					continue;

				var requirers = new HashSet<string>(StringComparer.Ordinal);
				if (grants.TryGetValue(building, out var granted))
					foreach (var name in granted)
						if (requirersByName.TryGetValue(name, out var list))
							requirers.UnionWith(list);

				if (requirers.Count > 0)
					gates[building] = requirers.Count;
			}

			return gates;
		}

		// H: the produced-queue list is non-empty and every queue in it is a research (Upgrade) queue. Fail closed on an empty list or an unknown queue.
		public static bool IsResearchHost(string[] queues, IReadOnlyDictionary<string, QueueCategoryCA.Category> categories) =>
			queues != null && queues.Length > 0
				&& queues.All(q => categories.TryGetValue(q, out var category) && category == QueueCategoryCA.Category.Upgrade);

		// TECH-DEF-01: the tech gate counts of this ruleset (see TechGateCounts), read from the actors. The queue categories come from QueueCategoryCA over
		// QueueMembershipsCA.From, the same derivation the unit builder uses.
		public static IReadOnlyDictionary<string, int> TechGateCounts(Ruleset rules)
		{
			var actors = rules.Actors.Values.Where(a => !a.Name.StartsWith('^')).ToList();
			var buildings = actors.Where(a => a.HasTraitInfo<BuildingInfo>()).ToList();
			var categories = QueueCategoryCA.ClassifyQueues(QueueMembershipsCA.From(rules));
			return TechGateCounts(
				buildings.Select(a => a.Name),
				buildings.ToDictionary(a => a.Name, a => a.TraitInfos<ProvidesPrerequisiteInfo>().Select(p => p.Prerequisite ?? a.Name).ToArray(), StringComparer.Ordinal),
				buildings.Where(a => a.HasTraitInfo<ProductionInfo>()).ToDictionary(a => a.Name, a => a.TraitInfos<ProductionInfo>().SelectMany(p => p.Produces).ToArray(), StringComparer.Ordinal),
				actors.ToDictionary(a => a.Name, a => RequiredPrerequisiteNames(a.TraitInfos<BuildableInfo>().SelectMany(x => x.Prerequisites)).ToArray(), StringComparer.Ordinal),
				categories);
		}

		static void AddTo(Dictionary<string, List<string>> map, string key, string value)
		{
			if (!map.TryGetValue(key, out var list))
				map[key] = list = new List<string>();
			list.Add(value);
		}

		static RoleFacts Collect(ActorInfo a, Ruleset rules, HashSet<string> infantryArmors, HashSet<string> vehicleArmors, bool givesTech)
		{
			var f = new RoleFacts
			{
				Mobile = a.HasTraitInfo<MobileInfo>(),
				Aircraft = a.HasTraitInfo<AircraftInfo>(),
				Building = a.HasTraitInfo<BuildingInfo>(),
				Attacks = a.HasTraitInfo<AttackBaseInfo>(),
				Cargo = a.HasTraitInfo<CargoInfo>(),
				Reveals = a.HasTraitInfo<RevealsShroudInfo>(),
				Repairs = a.HasTraitInfo<RepairsUnitsInfo>(),
				VTOL = a.TraitInfos<AircraftInfo>().FirstOrDefault()?.VTOL ?? false,
				Health = a.TraitInfos<HealthInfo>().Select(h => h.HP).DefaultIfEmpty().Max(),
				Speed = a.TraitInfos<MobileInfo>().Select(m => m.Speed).DefaultIfEmpty().Max(),
				Cost = a.TraitInfos<ValuedInfo>().Select(v => v.Cost).DefaultIfEmpty().Min(),
				PowerAmount = a.TraitInfos<PowerInfo>().Sum(p => p.Amount),
				GivesTech = givesTech
			};

			// Same evaluation as BotRoleSets.WeaponTargets: EnabledByDefault is not
			// trustworthy at ruleset-load time, so conditions are evaluated directly.
			foreach (var armament in a.TraitInfos<ArmamentInfo>()
				.Where(x => x.RequiresCondition == null || x.RequiresCondition.Evaluate(VariableExpression.NoVariables)))
			{
				if (armament.Weapon == null || !rules.Weapons.TryGetValue(armament.Weapon.ToLowerInvariant(), out var weapon))
					continue;

				if (weapon.ValidTargets.Overlaps(AirTargets))
					f.CanHitAir = true;
				if (weapon.ValidTargets.Overlaps(GroundTargets))
					f.CanHitGround = true;
				if (weapon.ValidTargets.Overlaps(HealRepairTargets))
					f.CanHeal = true;
				if (weapon.ValidTargets.Overlaps(InfantryTargets))
					f.HitsInfantryType = true;
				if (weapon.ValidTargets.Overlaps(VehicleTargets))
					f.HitsVehicleType = true;
				if (weapon.InvalidTargets.Overlaps(InfantryTargets))
					f.CantHitInfantry = true;
				if (weapon.InvalidTargets.Overlaps(VehicleTargets))
					f.CantHitVehicle = true;
				if (weapon.Range.Length > f.MaxRange)
					f.MaxRange = weapon.Range.Length;

				// The scoring profile AdaptiveCounterProduction uses: the highest-damage
				// DamageWarhead's Versus, read against each pooled armour class.
				var main = weapon.Warheads.OfType<DamageWarhead>().Where(d => d.Damage > 0)
					.OrderByDescending(d => d.Damage).FirstOrDefault();
				if (main == null)
					continue;

				f.VersusInfantry = Math.Max(f.VersusInfantry, BestVersus(main, infantryArmors));
				f.VersusVehicle = Math.Max(f.VersusVehicle, BestVersus(main, vehicleArmors));
			}

			return f;
		}

		static int BestVersus(DamageWarhead warhead, HashSet<string> armors)
		{
			var best = 0;
			foreach (var armor in armors)
				best = Math.Max(best, warhead.Versus.GetValueOrDefault(armor, 100));
			return best;
		}

		internal static int Percentile(IEnumerable<int> values, int percentile)
		{
			var sorted = values.Where(v => v > 0).OrderBy(v => v).ToArray();
			return sorted.Length == 0 ? int.MaxValue : sorted[(sorted.Length - 1) * percentile / 100];
		}
	}
}
