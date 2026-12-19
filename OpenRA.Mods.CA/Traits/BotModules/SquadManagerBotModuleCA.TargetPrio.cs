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
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenRA.GameRules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Projectiles;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>P0 (A) tp_kill telemetry: one target this squad has members on. Reference and counters only; no decision reads it.</summary>
	internal sealed class TpKillRecord
	{
		public Actor Target;
		public int FirstTick;
		public CPos LastCell;

		/// <summary>The last tick the seat saw this target (it was in the planner's observed set).</summary>
		public int LastSeenTick;
		public int Shooters;
	}

	/// <summary>TARGET-PRIO S1: one squad's plan state. Own state only; the targets are actors the seat sees now.</summary>
	internal sealed class TargetPrioSquadState
	{
		public readonly TargetPrioAllocator Alloc = new();
		internal CyclingVisit Cycling;
		internal bool GuardPursuit;
		internal HashSet<Actor> UnsafeRelease;
#if CAMEO_DEV_LOGGING
		internal int PrimaryWindow, SecondaryWindow;
#endif
		public Dictionary<Actor, Order> Pending;

		/// <summary>The target this module last ordered each member to attack (07 F4c: the module's own order record).</summary>
		public readonly Dictionary<Actor, Actor> Ordered = new();

		/// <summary>This visit's assignments, in member order.</summary>
		public readonly List<(Actor Member, Actor Target, TargetPrioAssignReason Reason)> Plan = new();

		/// <summary>Members ordered on a target by an earlier plan and free in this one: the caller sends them back to the attack-move.</summary>
		public readonly List<Actor> Released = new();

		public int LastVisitTick = -1;
		public int BlockStart;

		/// <summary>TP-2 S2 (f): this squad's sequence in its bot (creation order, from 1) and the real pairs of its last allocator plan.</summary>
		public int Seq;
		public int LastPairs;
		public string LastSummary;

		/// <summary>TP-2 S2-LEDGER (Fable A3): the serial of this squad's last ledger plan; a shooter's kept reservation must carry it.</summary>
		public int LedgerPlan;

		/// <summary>The pairs the quota charged at admission (shooters x targets seen): the secondary pass budgets against what is left of the quota after the true-up.</summary>
		public int AdmitCost;

		/// <summary>FOCUS-FIRE P0 (A, measuring only): this squad's counters since the last tp_visit row (SquadManagerBotModuleCA.TargetPrioMeasure.cs). No decision reads them.</summary>
		public int WinVisits, WinShooters, WinPlanned, WinFree, WinTargets, WinNoTargetVisits, WinNoVolley, WinNotInBlock, WinReleased;

		/// <summary>P0 (A): micro orders in the window (pull-back, kite, focus) and those the action budget refused; the tick each target was first ordered on (for tp_kill).</summary>
		public int WinMicroPull, WinMicroKite, WinMicroFocus, WinMicroRefused, WinKillDropped, WinKillUnseen;
		public readonly Dictionary<uint, TpKillRecord> FirstAssign = new();

		// Reused per plan (no allocation after the first visits).
		public readonly List<Actor> Shooters = new();
		public readonly List<Actor> Targets = new();
		public readonly List<TargetPrioCandidate> Candidates = new();
		public readonly List<Actor> Pruned = new();
		public readonly List<int> GroupOf = new();
		public readonly HashSet<Actor> MemberSet = new();
	}

	/// <summary>
	/// TARGET-PRIO stage 2, slice S1 (design TARGET_PRIO_01..07 + 06_RULINGS_01; USER 2026-12-07 "exact-kill group allocation").
	/// The ground attack state asks this partial for its focus plan:
	/// 1. candidates = the state's circle scan, only actors this seat SEES NOW (a frozen or remembered actor has no live health
	///    and is never a focus target, 06 3.1); each gets its class per (type, squad reach set) and goes through the
	///    combat-first filter (tp_combat_first), capped at 24 per group, nearest first;
	/// 2. allocator on (tp_alloc): exact-kill sets per group in the filter's order (06 4.2, 4.5 step 2), volleys from the
	///    members' own armament state (06 3.2), nominal damage per armour (07 3.3), impact = max(ready, move-in) + flight;
	///    need = the shown health (S1: no ledger yet; shots in flight and cross-squad reservations are slice S2);
	/// 3. allocator off, kernel on (tp_edps_kernel): each member takes its best eDPS candidate of the first group.
	/// Work is bounded: at most 40 members x 24 targets per plan (a bigger squad is planned in blocks on successive visits)
	/// and a per-tick pair quota per bot (a squad over it keeps its last plan). Fog-honest: reads only own state and the
	/// type, position and shown health of actors this seat sees now.
	/// </summary>
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateTpCombatFirst;
		AblationLatch ablateTpKernel;
		AblationLatch ablateTpFocusAll;
		AblationLatch ablateTpAlloc;
		AblationLatch ablateTpAllocSubset;
		AblationLatch ablateTpLethalFirst;

		internal bool TpCombatFirstOn => Info.TargetPrioCombatFirst && !IsTraitDisabled && !ablateTpCombatFirst.Off(Player, AblationIds.TargetPrioCombatFirst);
		internal bool TpKernelOn => Info.TargetPrioEdpsKernel && !IsTraitDisabled && !ablateTpKernel.Off(Player, AblationIds.TargetPrioEdpsKernel);
		internal bool TpFocusAllOn => Info.TargetPrioFocusAllSquads && !IsTraitDisabled && !ablateTpFocusAll.Off(Player, AblationIds.TargetPrioFocusAllSquads);

		/// <summary>06 section 8: tp_alloc needs tp_combat_first; with that row off the allocator is off.</summary>
		internal bool TpAllocOn => Info.TargetPrioAllocator && TpCombatFirstOn && !ablateTpAlloc.Off(Player, AblationIds.TargetPrioAllocator);

		/// <summary>TP-2 S2 (f): tp_quota_fair needs tp_alloc; off = the S1 quota.</summary>
		internal bool TpQuotaFairOn => Info.TargetPrioQuotaFair && TpAllocOn && !ablateTpQuotaFair.Off(Player, AblationIds.TargetPrioQuotaFair);

		AblationLatch ablateTpQuotaFair;
		readonly TargetPrioQuotaGate tpQuotaGate = new();
		int tpSquadSeq;

		/// <summary>TP-2 S2 (f) F2: the prep scans ran whether or not the plan is admitted, so they are charged either way.</summary>
		void TpChargePrep(int now, int units)
		{
			if (tpPairsTick != now)
			{
				tpPairsTick = now;
				tpPairsUsed = 0;
			}

			tpPairsUsed += units;
		}

		/// <summary>FOCUS-FIRE P0 part B: tp_secondary needs tp_alloc; off = a free shooter keeps the state's own order.</summary>
		AblationLatch ablateTpSecondary;
		internal bool TpSecondaryOn => Info.TargetPrioSecondary && TpAllocOn && !ablateTpSecondary.Off(Player, AblationIds.TargetPrioSecondary);

		/// <summary>TP-2 S1c: tp_alloc_subset needs tp_alloc; off = greedy + trim.</summary>
		internal bool TpAllocSubsetOn => Info.TargetPrioAllocSubset && TpAllocOn && !ablateTpAllocSubset.Off(Player, AblationIds.TargetPrioAllocSubset);

		static readonly ConditionalWeakTable<SquadCA, TargetPrioSquadState> TpStates = new();
		static readonly ConditionalWeakTable<Order, object> Withdrawn = new();

		internal bool TpLethalOn => Info.TargetPrioLethalFirst && TpAllocSubsetOn && TpLedgerOn &&
			!ablateTpLethalFirst.Off(Player, AblationIds.TargetPrioLethalFirst);

		// Deferred orders preserve their identity through the single-unit gate.
		public static bool TpWithdrawn(Order order) => order != null && Withdrawn.TryGetValue(order, out _);

		static void Withdraw(TargetPrioSquadState st, Actor member)
		{
			if (st.Pending != null && st.Pending.Remove(member, out var old))
				Withdrawn.GetOrCreateValue(old);
		}

		internal void TpStage(TargetPrioSquadState st, Actor member, Order order)
		{
			if (!TpLethalOn)
				return;

			Withdraw(st, member);
			(st.Pending ??= new())[member] = order;
		}

		internal void TpCancelMember(SquadCA owner, Actor member)
		{
			if (!TpLethalOn || !TpStates.TryGetValue(owner, out var st))
				return;

			Withdraw(st, member);
#if CAMEO_DEV_LOGGING
			if (st.GuardPursuit)
				ShooterOf(member).Origin = default;
#endif
			st.Ordered.Remove(member);
			tpLedger.ForgetShooter(member.ActorID);
		}

		internal void TpRecall(SquadCA owner)
		{
			if (!TpStates.TryGetValue(owner, out var st) || !TpLethalOn)
				return;

#if CAMEO_DEV_LOGGING
			if (st.GuardPursuit)
				foreach (var member in st.Ordered.Keys)
					ShooterOf(member).Origin = default;
#endif
			CancelQueued(st, tpLedger);
		}

		static void CancelQueued(TargetPrioSquadState st, TargetPrioLedger ledger)
		{
			if (st.Pending != null)
			{
				foreach (var order in st.Pending.Values)
					Withdrawn.GetOrCreateValue(order);
				st.Pending.Clear();
			}

			st.Ordered.Clear();
			st.LedgerPlan = 0;
			ledger.EndSquad(st.Seq);
		}
		static readonly ConditionalWeakTable<Actor, TpShooter> TpShooters = new();

		TargetPrioClassCache tpClasses;
		HashSet<string> tpTechBuildings;
		readonly Dictionary<(string Attacker, string Victim), long> tpStrengthPair = new();
		IBotLearnedKnobs tpKnobs;
		bool tpKnobsLooked;
		int tpPairsTick = -1;
		int tpPairsUsed;

		// TP-2 S1c (Fable F1 ruling): the subset-search step budget, per bot per tick, on its own counter (not in the pair quota).
		int tpStepsTick = -1;
		int tpStepsUsed;

		sealed class TpShooter
		{
			public Armament[] Arms;
			public AmmoPool[] Pools;
			public IFirepowerModifier[] Firepower;
			public int Speed;

			// TP-2 S2-LEDGER (row tp_ledger): the last armament sample (07 F3 a) and the cached traits of a detected shot.
			public int SampleTick = -1;
			public int[] SampleDelay;
			public int[] SampleBurst;
			public bool[] SampleDisabled;
			public IReloadModifier[] Reload;
			public int[] ReloadValues;
			public AttackFollow[] Follow;

			// Fable A3: the reservation the last ledger plan made for this shooter (plan serial, target, volley, landing offset a).
			public int ResPlan;
			public uint ResTarget;
			public long ResVolley;
			public int ResOffset;
#if CAMEO_DEV_LOGGING
			public PursuitOrigin Origin;
#endif
		}

		AblationLatch ablateTpFocusGuerrilla;
		AblationLatch ablateTpFocusHarass;
		AblationLatch ablateTpFocusStealth;
		AblationLatch ablateTpFocusProtection;

		internal bool TpFocusGuerrillaOn => Info.TargetPrioFocusGuerrilla && !IsTraitDisabled && !ablateTpFocusGuerrilla.Off(Player, AblationIds.TargetPrioFocusGuerrilla);
		internal bool TpFocusHarassOn => Info.TargetPrioFocusHarass && !IsTraitDisabled && !ablateTpFocusHarass.Off(Player, AblationIds.TargetPrioFocusHarass);
		internal bool TpFocusStealthOn => Info.TargetPrioFocusStealth && !IsTraitDisabled && !ablateTpFocusStealth.Off(Player, AblationIds.TargetPrioFocusStealth);
		internal bool TpFocusProtectionOn => Info.TargetPrioFocusProtection && !IsTraitDisabled && !ablateTpFocusProtection.Off(Player, AblationIds.TargetPrioFocusProtection);

		/// <summary>
		/// The squad types the focus plan runs for (01 3.5; USER 2026-12-08: focus fire for every squad). Rush always; Guerrilla, Harass, Stealth and
		/// Protection each behind their own row (S1b), inside their own purpose (<see cref="TargetPrioPurposes.Of"/>); the other ground types behind
		/// tp_focus_all_squads. Air and naval squads get their kernel in slice S4.
		/// </summary>
		internal bool TargetPrioFocusApplies(SquadCA owner)
		{
			if (!TpAllocOn && !TpKernelOn)
				return false;

			return owner.Type switch
			{
				SquadCAType.Rush => true,
				SquadCAType.Guerrilla => TpFocusGuerrillaOn,
				SquadCAType.Harass => TpFocusHarassOn,
				SquadCAType.Stealth => TpFocusStealthOn,
				SquadCAType.Protection => TpFocusProtectionOn,
				SquadCAType.Air or SquadCAType.Fighter or SquadCAType.Gunship or SquadCAType.Bomber or SquadCAType.Naval => false,
				_ => TpFocusAllOn
			};
		}

		/// <summary>The harvester raid's strike (RaidHarvState): any raid squad, by its own type's row.</summary>
		internal bool TargetPrioRaidStrikeApplies(SquadCA owner)
		{
			return owner.Type is SquadCAType.Guerrilla or SquadCAType.Harass && TargetPrioFocusApplies(owner);
		}

		/// <summary>Load-time part (PERF RULE: no first-use spike after tick 10): the tag map and the tech-building set.</summary>
		void TargetPrioWarmUp()
		{
			if (!Info.TargetPrioCombatFirst && !Info.TargetPrioAllocator && !Info.TargetPrioEdpsKernel)
				return;

			tpTechBuildings ??= TargetPrioRules.TechBuildings(World.Map.Rules, TargetTags);
			tpClasses ??= new TargetPrioClassCache(TpClassify);
			TargetPrioWarmModels();
		}

		/// <summary>Rulesets whose effective weapon models and unit profiles are already built (LAG-RCA-02; once per ruleset, shared by every bot).</summary>
		static readonly ConditionalWeakTable<Ruleset, object> TpModelsWarmed = new();

		/// <summary>
		/// LAG-RCA-02 (12-09 playtests: one SquadManager call of 2,194 ms in window 6619-6919 and of 1,824 ms in 5419-5719; each window
		/// holds that game's FIRST tp_plan, t=6663 and t=5492). The load-time warm-up built only the MiniYaml mirror; everything the first
		/// plan reads was lazy: BotTargetModel's corpus scans (every actor resolved with its inheritance for the armor census and HP
		/// buckets, every weapon for the median range), each weapon's model, and each actor's effective profile (TpVolley, TpStrength).
		/// All of it is static rules data, so it is built here once per ruleset, at load (PERF RULE: one-time work on the loading screen).
		/// Decisions are unchanged: the same memoised values, computed earlier. Called from Created (every module instance, enabled or
		/// not, so a personality switched in later finds it warm) and from the TraitEnabled warm-up.
		/// </summary>
		void TargetPrioWarmModels()
		{
			// Fable N2 (82B4BE4B): Created runs for every player of every world (shell map, editor, human seats); only a bot plans.
			if (!Player.IsBot)
				return;

			if (!Info.TargetPrioCombatFirst && !Info.TargetPrioAllocator && !Info.TargetPrioEdpsKernel)
				return;

			var rules = World.Map.Rules;
			var table = BotWeaponModelTable.Get(rules);
			if (TpModelsWarmed.TryGetValue(rules, out _))
				return;

			TpModelsWarmed.Add(rules, new object());
			if (!table.Available)
				return;

			var weapons = new List<string>();
			foreach (var info in rules.Actors.Values)
				foreach (var arm in info.TraitInfos<ArmamentInfo>())
					if (arm.Weapon != null)
						weapons.Add(arm.Weapon);

			table.WarmUp(weapons);

			foreach (var info in rules.Actors.Values)
			{
				if (!info.HasTraitInfo<IHealthInfo>())
					continue;

				try
				{
					BotUnitProfiles.Get(rules, info, true);
				}
				catch (Exception e)
				{
					// An actor the profile cannot model is built (and fails) on first sight as before; the warm-up never stops the load.
					Log.Write("debug", $"TargetPrioWarmModels: profile of {info.Name} failed: {e.Message}");
				}
			}
		}

		TargetClass TpClassify(string type, BitSet<TargetableType> reach)
		{
			if (!World.Map.Rules.Actors.TryGetValue(type, out var info))
				return TargetClass.Other;

			tpTechBuildings ??= TargetPrioRules.TechBuildings(World.Map.Rules, TargetTags);
			var isBuilding = info.HasTraitInfo<BuildingInfo>();
			var valid = new List<BitSet<TargetableType>>();
			foreach (var arm in info.TraitInfos<ArmamentInfo>())
				if (arm.WeaponInfo != null)
					valid.Add(arm.WeaponInfo.ValidTargets);

			TargetTags.TryGetValue(type, out var tags);
			var harvester = info.HasTraitInfo<HarvesterInfo>() || (tags != null && tags.Contains(BotTargetTags.Harvester));
			var highValue = isBuilding && (TargetPrioClass.HasAnyTag(tags, TargetPrioClass.HighValueTags) || tpTechBuildings.Contains(type));
			var defence = (tags != null && tags.Contains(BotTargetTags.Defence))
				|| (UnitRoles?.ActorRoles != null && UnitRoles.ActorRoles.TryGetValue(type, out var roles) && roles.Contains("defence"));

			return TargetPrioClass.Classify(isBuilding, TargetPrioReach.CanHit(valid, reach), harvester, highValue, defence);
		}

		int TpKnob(string key, int prior, int min, int max)
		{
			if (!tpKnobsLooked)
			{
				tpKnobsLooked = true;
				tpKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
			}

			return RefineryLearn.Resolve(tpKnobs, key, prior, min, max);
		}

		static TpShooter ShooterOf(Actor a)
		{
			return TpShooters.GetValue(a, actor => new TpShooter
			{
				Arms = actor.TraitsImplementing<Armament>().ToArray(),
				Pools = actor.TraitsImplementing<AmmoPool>().ToArray(),
				Firepower = actor.TraitsImplementing<IFirepowerModifier>().ToArray(),
				Speed = actor.Info.TraitInfoOrDefault<MobileInfo>()?.Speed ?? 0
			});
		}

		/// <summary>Ticks of flight over <paramref name="dist"/> (07 3.4): the mean bullet speed, the missile speed, 0 for instant or unknown projectiles.</summary>
		static int FlightTicks(IProjectileInfo projectile, int dist)
		{
			var speed = projectile switch
			{
				BulletInfo b when b.Speed.Length > 1 => (b.Speed[0].Length + b.Speed[1].Length) / 2,
				BulletInfo b when b.Speed.Length == 1 => b.Speed[0].Length,
				MissileInfo m => m.Speed.Length,
				_ => 0
			};

			return speed <= 0 ? 0 : (dist + speed - 1) / speed;
		}

		/// <summary>
		/// The next volley of <paramref name="shooter"/> on <paramref name="target"/> (06 3.2-3.4): shots by the armament state
		/// (ready: full burst; mid-burst: the rest; reloading: 0 beyond the horizon), capped by ammunition, nominal damage per
		/// shot against the target type's armour with the shooter's own firepower modifiers. Returns 0 when it cannot hit inside
		/// the horizon. <paramref name="modelled"/> is false when a valid armament has no weapon model (not an allocator shooter).
		/// </summary>
		long TpVolley(Actor shooter, Actor target, string armor, int horizon, BotWeaponModelTable table, out int impact, out int cycle, out bool modelled,
			int withdrawal, out bool stationary, out bool unreachable, TargetPrioSquadState pursuit = null)
		{
			impact = 0;
			cycle = 1;
			modelled = true;
			stationary = false;
			unreachable = false;
			var s = ShooterOf(shooter);
			var dist = (target.CenterPosition - shooter.CenterPosition).HorizontalLength;
			double total = 0;
			var latest = -1;
			bool? allowed = null;

			// ChatGPT round 4 FF01: a pool is shared by its armaments, so its ammunition is budgeted ONCE per call (ammo used so far),
			// and one shot costs the armament's AmmoUsage (not 1).
			Span<int> poolUsed = stackalloc int[s.Pools.Length];
			foreach (var arm in s.Arms)
			{
				// FF02: a paused armament cannot fire (Armament.CanFire), and a target inside the minimum range cannot be hit.
				if (arm.IsTraitDisabled || arm.IsTraitPaused || !arm.Weapon.IsValidAgainst(target, shooter))
					continue;

				// Armament.CanFire: blocked while the target is inside MinRange (2D, inclusive: Target.IsInRange uses <=).
				if (arm.Weapon.MinRange != WDist.Zero && dist <= arm.Weapon.MinRange.Length)
					continue;

				var model = table?.Compute(arm.Info.Weapon);
				var perShot = model?.NominalPerShotAgainst(armor);
				if (perShot is not double shot)
				{
					modelled = false;
					continue;
				}

				var weaponBurst = Math.Max(1, arm.Weapon.Burst);
				int shots;
				int ready;
				if (arm.Burst < weaponBurst)
				{
					shots = arm.Burst;
					ready = arm.FireDelay;
				}
				else if (arm.FireDelay <= 0)
				{
					shots = weaponBurst;
					ready = 0;
				}
				else
				{
					ready = arm.FireDelay;
					shots = arm.FireDelay <= horizon ? weaponBurst : 0;
				}

				var usage = arm.Info.AmmoUsage;
				if (usage > 0)
					for (var i = 0; i < s.Pools.Length; i++)
						if (s.Pools[i].Info.Armaments.Contains(arm.Info.Name))
							shots = Math.Min(shots, Math.Max(0, s.Pools[i].CurrentAmmoCount - poolUsed[i]) / usage);

				if (shots <= 0)
					continue;

				var range = arm.MaxRange().Length;
				var moveIn = CyclingVisit.ClosingTicks(dist - range, s.Speed, withdrawal);
				if (moveIn == int.MaxValue)
				{
					unreachable |= withdrawal > 0 && s.Speed > 0;
					continue;
				}

				var percent = 100;
				foreach (var f in s.Firepower)
					percent = percent * f.GetFirepowerModifier(arm.Info.Name) / 100;

				// FF02: shot i leaves at ready + the burst gaps before it and lands one flight later; only the shots landing inside
				// the horizon are credited, and the impact is the last credited landing (not one arrival for the whole burst).
				var flight = FlightTicks(arm.Weapon.Projectile, dist);
				var leave = Math.Max(ready, moveIn);
				// Check only a moving arm. An in-range weapon on this shooter remains eligible.
				if (moveIn > 0 && pursuit != null && pursuit.GuardPursuit &&
					!(allowed ??= SafePursuit(shooter, target, horizon, pursuit.Cycling)))
				{
					if (pursuit.Ordered.TryGetValue(shooter, out var last) && last == target)
						(pursuit.UnsafeRelease ??= new()).Add(shooter);
					continue;
				}
				var fired = weaponBurst - Math.Max(0, Math.Min(arm.Burst, weaponBurst));
				if (arm.Burst >= weaponBurst)
					fired = 0;

				var credited = 0;
				for (var i = 0; i < shots; i++)
				{
					var a = leave + flight;
					if (a > horizon)
						break;

					credited++;
					latest = Math.Max(latest, a);
					leave += TpGapAfter(arm.Weapon.BurstDelays, fired + i);
				}

				if (credited <= 0)
					continue;

				if (usage > 0)
					for (var i = 0; i < s.Pools.Length; i++)
						if (s.Pools[i].Info.Armaments.Contains(arm.Info.Name))
							poolUsed[i] += credited * usage;

				stationary |= moveIn == 0 && shot > 0 && percent > 0;
				total += shot * credited * percent / 100;
				cycle = Math.Max(cycle, arm.Weapon.ReloadDelay);
			}

			if (latest < 0 || total <= 0)
				return 0;

			impact = latest;
			return (long)Math.Floor(total);
		}

		/// <summary>Armament.UpdateBurst: the delay after the shot that leaves <c>Burst</c> at (Weapon.Burst - firedIndex - 1): one entry for all gaps, else one per gap.</summary>
		static int TpGapAfter(ImmutableArray<int> delays, int firedIndex)
		{
			if (delays.IsDefaultOrEmpty)
				return 0;

			return delays.Length == 1 ? delays[0] : delays[Math.Clamp(firedIndex, 0, delays.Length - 1)];
		}

		/// <summary>07 F1: v(j) = the summed damage per tick the target type deals to the squad's members x 1000 (Combat, Defence), floor 1; cost otherwise. By type only.</summary>
		long TpStrength(TargetClass c, Actor target, List<Actor> members)
		{
			if (c is not (TargetClass.Combat or TargetClass.Defence))
				return target.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;

			var rules = World.Map.Rules;
			long sum = 0;
			foreach (var m in members)
			{
				var key = (target.Info.Name, m.Info.Name);
				if (!tpStrengthPair.TryGetValue(key, out var v))
				{
					var dpt = BotUnitProfiles.Get(rules, target.Info, true).DamagePerTickAgainst(BotUnitProfiles.Get(rules, m.Info, true), true);
					tpStrengthPair[key] = v = (long)Math.Round(dpt * 1000, MidpointRounding.AwayFromZero);
				}

				sum += v;
			}

			return Math.Max(1, sum);
		}

		/// <summary>
		/// Plans the focus of one squad visit. <paramref name="scanned"/> is the state's circle scan (already through the
		/// observed-enemy predicate). <paramref name="members"/> = the members the state lets the plan order (null = every member);
		/// <paramref name="purpose"/> orders the groups (S1b); <paramref name="strike"/> is the Strike purpose's target.
		/// Fills the state's <c>Plan</c> and <c>Released</c>; the caller issues the orders.
		/// </summary>
		internal TargetPrioSquadState TargetPrioPlan(SquadCA owner, IReadOnlyList<Actor> scanned, IReadOnlyList<Actor> members = null,
			TargetPrioPurpose purpose = TargetPrioPurpose.Main, Actor strike = null)
		{
			var st = TpStates.GetValue(owner, _ => new TargetPrioSquadState());
			var now = World.WorldTick;
			var measured = st.LastVisitTick >= 0;
			var interval = st.LastVisitTick < 0 ? 1 : Math.Max(1, now - st.LastVisitTick);
			st.LastVisitTick = now;

			// TP-2 S2 (f) (row tp_quota_fair, default off): read once per visit.
			var fair = TpQuotaFairOn;
			if (st.Seq == 0)
				st.Seq = ++tpSquadSeq;
			st.Plan.Clear();
			st.Released.Clear();
			st.Cycling?.Start();
			st.UnsafeRelease?.Clear();
			st.GuardPursuit = GuardPursuit && purpose != TargetPrioPurpose.Strike &&
				owner.Type is not (SquadCAType.Air or SquadCAType.Naval or SquadCAType.Fighter or SquadCAType.Gunship or SquadCAType.Bomber);

			// FOCUS-FIRE P0 (A, measuring only): a target this squad had members on died since the last visit.
			if (DecisionLogOn)
				TpKillScan(owner, st, purpose);

			// Drop records of dead members and dead or unseen targets.
			st.Pruned.Clear();
			st.MemberSet.Clear();
			if (members != null)
				foreach (var m in members)
					st.MemberSet.Add(m);

			foreach (var kv in st.Ordered)
				if (kv.Key.IsDead || !kv.Key.IsInWorld || kv.Value.IsDead || !kv.Value.IsInWorld || !IsNotHiddenUnit(kv.Value)
					|| (members != null && !st.MemberSet.Contains(kv.Key)))
					st.Pruned.Add(kv.Key);

			// Fable A4 (arming, 32ec768f): a member dead, gone or out of the squad ends its reservations at once (row tp_ledger only).
			var ledgerOn = TpLedgerOn;
			foreach (var a in st.Pruned)
			{
				st.Ordered.Remove(a);
				if (TpLethalOn)
				{
					Withdraw(st, a);
					tpLedger.ForgetShooter(a.ActorID);
				}
				else if (ledgerOn && (a.IsDead || !a.IsInWorld || (members != null && !st.MemberSet.Contains(a))))
					tpLedger.ForgetShooter(a.ActorID);
			}

			// Targets: seen now only.
			st.Targets.Clear();
			foreach (var t in scanned)
				if (!t.IsDead && t.IsInWorld && IsNotHiddenUnit(t) && t.TraitOrDefault<IHealth>() is { HP: > 0 })
					st.Targets.Add(t);

			// Shooters: one block of at most 40 members by member index, rotating on successive visits (06 section 7).
			var count = members?.Count ?? owner.Units.Count;
			if (st.BlockStart >= count)
				st.BlockStart = 0;

			st.Shooters.Clear();
			for (var k = 0; k < count && st.Shooters.Count < TargetPrioAllocator.MaxShooters; k++)
			{
				var index = (st.BlockStart + k) % count;
				var a = members != null ? members[index] : owner.Units[index].Actor;
				if (!a.IsDead && a.IsInWorld && ShooterOf(a).Arms.Length > 0)
					st.Shooters.Add(a);
			}

			st.BlockStart = count > TargetPrioAllocator.MaxShooters ? (st.BlockStart + TargetPrioAllocator.MaxShooters) % count : 0;

			if (st.Targets.Count == 0 || st.Shooters.Count == 0)
			{
				// S2 (f): nothing to plan, so the squad does not wait for the quota either.
				if (fair)
				{
					TpChargePrep(now, scanned.Count + count);
					tpQuotaGate.Leave(st.Seq);
				}

#if CAMEO_DEV_LOGGING
				if (st.Cycling != null)
				{
					st.Cycling.Sampled = false;
					st.Cycling.SampleSide = 0;
					st.Cycling.Own = null;
				}
#endif
				ReleaseAll(st);
				return st;
			}

			// Quota (06 section 7): pairs per world tick per bot; over it the squad keeps its last plan.
			if (tpPairsTick != now)
			{
				tpPairsTick = now;
				tpPairsUsed = 0;
			}

			// Fable F1: every group of the purpose is planned in this visit, so the charge is shooters x all seen targets (each target is in one group).
			var cost = st.Shooters.Count * st.Targets.Count;
			if (fair)
				TpChargePrep(now, scanned.Count + count);

			// S2 (f) F3 + F4: the gate keeps the first-squad rule and carries refused squads in FIFO order (one over-quota carry per tick).
			// Fable N1: a first visit has no measured interval (0), so the gate does not prune it by the placeholder 1.
			if (fair ? !tpQuotaGate.Admit(st.Seq, now, measured ? interval : 0, tpPairsUsed, cost, Math.Max(1, Info.TargetPrioPairQuota))
				: tpPairsUsed > 0 && tpPairsUsed + cost > Math.Max(1, Info.TargetPrioPairQuota))
			{
				if (st.GuardPursuit)
				{
					foreach (var pair in st.Ordered)
						if (!StillStationary(pair.Key, pair.Value))
						{
							(st.UnsafeRelease ??= new()).Add(pair.Key);
							st.Released.Add(pair.Key);
						}

					foreach (var member in st.Released)
						st.Ordered.Remove(member);
				}

				KeepLastPlan(st);

				// Fable A3 (row tp_ledger only): the refused squad keeps firing on its last plan, so its shots are sampled and its kept reservations renewed.
				if (ledgerOn)
					TpLedgerKeep(st, now);

				TpLog(owner, st, "quota", 0, 0, 0, 0, purpose);
				return st;
			}

			tpPairsUsed += cost;
			st.AdmitCost = cost;

			// Class and group of every target, for this squad's reach set.
			tpClasses ??= new TargetPrioClassCache(TpClassify);
			var reachTypes = new List<BitSet<TargetableType>>(st.Shooters.Count);
			foreach (var a in st.Shooters)
				reachTypes.Add(a.GetEnabledTargetTypes());

			var reach = TargetPrioReach.Union(reachTypes);
			var centre = owner.CenterPosition;
			st.Candidates.Clear();
			foreach (var t in st.Targets)
				st.Candidates.Add(new TargetPrioCandidate(t.ActorID, tpClasses.Get(t.Info.Name, reach), true, (t.CenterPosition - centre).HorizontalLengthSquared));

			var order = TargetPrioFilter.LineOrder;
			var filter = TpCombatFirstOn;

			// S1b: the purpose's groups. Main = the Line groups of the combat-first filter; a raid, a defence squad and a stealth strike
			// put their own preferred targets first and everything else second (no combat-first filter): the allocator then only removes
			// spread and overkill inside that order.
			var groups = TargetPrioPurposes.GroupCount(purpose, filter ? order.Length + 1 : 1);
			st.GroupOf.Clear();
			for (var k = 0; k < st.Candidates.Count; k++)
			{
				var preferred = purpose != TargetPrioPurpose.Main && TpPreferred(owner, purpose, st.Targets[k], strike);
				st.GroupOf.Add(TargetPrioPurposes.GroupOf(purpose, GroupIndex(order, filter, st.Candidates[k]), preferred));
			}
			var horizon = TpKnob("tp.alloc_horizon_ticks", Info.TargetPrioAllocHorizonTicks, 10, 150);
			var margin = TpKnob("tp.alloc_margin", Info.TargetPrioAllocMarginPermille, 1000, 1500);
			var table = BotWeaponModelTable.Get(World.Map.Rules);

			if (TpAllocOn)
			{
				if (purpose != TargetPrioPurpose.Strike && owner.Type is not (SquadCAType.Air or SquadCAType.Naval or SquadCAType.Fighter or SquadCAType.Gunship or SquadCAType.Bomber)
					&& CyclingOn)
				{
					var visit = st.Cycling ??= new CyclingVisit();
					visit.Prepare(st.Targets, centre, now, TpKnob(CyclingKey, Info.CyclingWithdrawHpPermille, 1, 1000));
#if CAMEO_DEV_LOGGING
					if (visit.Active)
						CyclingCredit(visit, st.Targets);
#endif
				}

#if CAMEO_DEV_LOGGING
				st.PrimaryWindow = horizon;
#endif
				PlanAllocator(owner, st, groups, horizon, margin, interval, table, purpose);
			}
			else
				PlanKernel(st, horizon, table);

			// S2 (f) F1 true-up: the admission charged shooters x all seen targets; the plan read only st.LastPairs (each group capped at 24).
			if (fair)
				tpPairsUsed = Math.Max(0, tpPairsUsed + st.LastPairs - cost);

			// Members the module ordered earlier and that have no target now go back to the attack-move.
			foreach (var kv in st.Ordered)
			{
				var still = false;
				foreach (var p in st.Plan)
					if (p.Member == kv.Key)
					{
						still = true;
						break;
					}

				if (!still && st.Shooters.Contains(kv.Key))
				{
					if (st.GuardPursuit && !StillStationary(kv.Key, kv.Value))
						(st.UnsafeRelease ??= new()).Add(kv.Key);
					st.Released.Add(kv.Key);
				}
			}

			foreach (var a in st.Released)
				st.Ordered.Remove(a);

			return st;
		}

		void ReleaseAll(TargetPrioSquadState st)
		{
			foreach (var kv in st.Ordered)
				st.Released.Add(kv.Key);

			st.Ordered.Clear();

			// TP-2 S2-LEDGER: nothing planned = no commitment left (07 F4b).
			if (st.Seq != 0 && TpLedgerOn)
				tpLedger.EndSquad(st.Seq);
		}

		void KeepLastPlan(TargetPrioSquadState st)
		{
			foreach (var kv in st.Ordered)
				st.Plan.Add((kv.Key, kv.Value, TargetPrioAssignReason.KillSet));
		}

		/// <summary>The groups of the filter's order that hold a candidate, in order; with the filter off one group of all candidates.</summary>
		static int GroupIndex(TargetPrioGroup[] order, bool filter, in TargetPrioCandidate c)
		{
			return filter ? TargetPrioFilter.GroupOf(order, c) : 0;
		}

		/// <summary>
		/// S1b: the purpose's preferred rule on one seen actor, by type and position only. Harass: a harvester or a type with one of the squad's
		/// priority tags (the raid's own preference). Defence: an armed non-building (the DEFENCE pick's ArmedAttacker rule). Strike: the strike target.
		/// </summary>
		bool TpPreferred(SquadCA owner, TargetPrioPurpose purpose, Actor t, Actor strike)
		{
			var info = t.Info;
			var tags = purpose == TargetPrioPurpose.Harass ? TagsOf(info) : null;
			var harvesterOrTag = purpose == TargetPrioPurpose.Harass
				&& (info.HasTraitInfo<HarvesterInfo>() || (tags != null && (tags.Contains(BotTargetTags.Harvester) || tags.Overlaps(owner.PriorityTags))));
			var armed = purpose == TargetPrioPurpose.Defence
				&& info.HasTraitInfo<AttackBaseInfo>() && !info.HasTraitInfo<BuildingInfo>() && !info.HasTraitInfo<HuskInfo>();
			return TargetPrioPurposes.Preferred(purpose, harvesterOrTag, armed, strike != null && t == strike);
		}

		void PlanAllocator(SquadCA owner, TargetPrioSquadState st, int groups, int horizon, int margin, int interval, BotWeaponModelTable table, TargetPrioPurpose purpose)
		{
			var alloc = st.Alloc;
			var kept = new List<TargetPrioCandidate>(TargetPrioAllocator.MaxTargets);
			var keptActors = new List<Actor>(TargetPrioAllocator.MaxTargets);
			var free = new List<Actor>(st.Shooters);
			int covered = 0, partial = 0, pairs = 0, targets = 0;

			// TP-2 S1c (row tp_alloc_subset, default off): read once per visit; every group's plan uses the same setting.
			var subset = TpAllocSubsetOn;
			var cycling = st.Cycling is { Active: true } ? st.Cycling : null;
			var now = World.WorldTick;
			if (tpStepsTick != now)
			{
				tpStepsTick = now;
				tpStepsUsed = 0;
			}

			var approximate = false;
			var steps = 0;

			// FOCUS-FIRE P0 (A, measuring only): which free shooters never had a positive volley against any candidate (tp_visit free_no_volley).
			var measure = DecisionLogOn;
			if (measure)
				tpHadVolley.Clear();

			// FOCUS-FIRE P0 (B, row tp_secondary, default off): the kept targets of every group with the damage the plan put on them, for the secondary pass.
			var secondary = TpSecondaryOn;
			var secActors = tpSecActors;
			var secGroup = tpSecGroup;
			var secNeed = tpSecNeed;
			var secPlanned = tpSecPlanned;
			var secDist = tpSecDist;
			if (secondary)
			{
				secActors.Clear();
				secGroup.Clear();
				secNeed.Clear();
				secPlanned.Clear();
				secDist.Clear();
			}

			// TP-2 S2-LEDGER (row tp_ledger, default off): shots since the last sample, then this plan replaces the squad's reservations.
			var ledger = TpLedgerOn;
			long ledgerWork = 0;
			var held = 0;
			if (ledger)
			{
				ledgerWork = TpLedgerVisit(st, now, table);
				tpLedger.ReplaceSquad(st.Seq);
				st.LedgerPlan = ++tpLedgerPlanSerial;
			}

			for (var g = 0; g < groups && free.Count > 0; g++)
			{
				kept.Clear();
				for (var k = 0; k < st.Candidates.Count; k++)
					if (st.GroupOf[k] == g)
						kept.Add(st.Candidates[k]);

				if (kept.Count == 0)
					continue;

				TargetPrioFilter.Cap(kept);
				keptActors.Clear();
				foreach (var c in kept)
					foreach (var t in st.Targets)
						if (t.ActorID == c.Id)
						{
							keptActors.Add(t);
							break;
						}

				// Allocator shooters: members with a modelled valid weapon; the rest stay free for the next group or the attack-move.
				alloc.Reset(free.Count, keptActors.Count);
				cycling?.BeginGroup(free.Count);
				alloc.Interval = interval;
				alloc.Horizon = horizon;
				alloc.MarginPermille = margin;
				alloc.SubsetSearch = subset;
				alloc.LethalFirst = TpLethalOn;
				alloc.SubsetStepBudget = Math.Max(0, TargetPrioAllocator.SubsetStepCap - tpStepsUsed);
				for (var i = 0; i < free.Count; i++)
				{
					var m = free[i];
					alloc.ShooterId[i] = m.ActorID;
					alloc.PreviousTargetId[i] = st.Ordered.TryGetValue(m, out var prev) ? prev.ActorID : 0;
				}

				for (var j = 0; j < keptActors.Count; j++)
				{
					var t = keptActors[j];
					var armor = BotUnitProfiles.Get(World.Map.Rules, t.Info, true).Armor;
					alloc.TargetId[j] = t.ActorID;
					// Known bias (ChatGPT round 4 FF03): need is the shown HP; target-side damage modifiers and shields are not read (not
					// observable without opening the target's traits), so a shielded or damage-reduced target is under-estimated in need.
					alloc.Need[j] = t.TraitOrDefault<IHealth>()?.HP ?? 0;
					if (ledger)
					{
						// Fable A5: one pass over the ledger's entries and reservations per kept target.
						alloc.Need[j] = TpLedgerNeed(st, t, alloc.Need[j], now, interval, out var isHeld);
						tpHeld[j] = isHeld;
						ledgerWork += tpLedger.EntryCount + tpLedger.ReservationCount;
					}

					alloc.Strength[j] = TpStrength(kept[j].Class, t, free);
					alloc.Cost[j] = t.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
					alloc.DistSq[j] = kept[j].DistSq;
					var withdrawal = cycling?.Speed(t.ActorID) ?? 0;
					for (var i = 0; i < free.Count; i++)
					{
						var volley = TpVolley(free[i], t, armor, horizon, table, out var impact, out var cycle, out var modelled,
							withdrawal, out var stationary, out var unreachable, st);
						if (!modelled || volley <= 0)
						{
							if (cycling != null && unreachable && modelled)
							{
								cycling.Unreachable++;
								if (alloc.PreviousTargetId[i] == t.ActorID)
									cycling.CannotClose(free[i].ActorID, t.ActorID);
							}

							continue;
						}

						if (cycling != null)
						{
							if (!cycling.Allows(free[i].ActorID, t.ActorID))
								continue;

							if (alloc.Need[j] > 0)
								cycling.Pair(i, j, stationary, alloc.PreviousTargetId[i] == t.ActorID);
						}

						if (measure)
							tpHadVolley.Add(free[i]);

						var p = TargetPrioAllocator.Pair(i, j);
						alloc.Volley[p] = volley;
						alloc.Impact[p] = impact;
						alloc.CycleTicks[i] = Math.Max(alloc.CycleTicks[i], cycle);
					}
				}

				if (cycling != null)
					for (var i = 0; i < free.Count; i++)
						cycling.Filter(i, g, alloc);

				alloc.Plan();
				pairs += alloc.Pairs;

				// S1c: the search steps spend the bot's per-tick step budget (4096 shared by every plan of the tick; 0 with the row off).
				tpStepsUsed += alloc.SubsetSteps;
				steps += alloc.SubsetSteps;
				approximate |= alloc.Approximate;
				targets += keptActors.Count;
				for (var j = 0; j < keptActors.Count; j++)
				{
					// Fable A2: a held target (need 0) is counted as held, not as covered.
					if (ledger && tpHeld[j])
						held++;
					else if (alloc.State[j] == TargetPrioTargetState.Covered)
						covered++;
					else if (alloc.State[j] == TargetPrioTargetState.Partial)
						partial++;
				}

				if (secondary)
				{
					// This group's targets in group order (a held target has need 0 and takes no secondary), then the damage the plan put on each.
					var first = secActors.Count;
					for (var j = 0; j < keptActors.Count && secActors.Count < TargetPrioSecondary.MaxTargets; j++)
					{
						secActors.Add(keptActors[j]);
						secGroup.Add(g);
						secNeed.Add(ledger && tpHeld[j] ? 0 : alloc.Need[j]);
						secPlanned.Add(0);
						secDist.Add(alloc.DistSq[j]);
					}

					for (var i = 0; i < free.Count; i++)
						if (alloc.Assigned[i] >= 0 && first + alloc.Assigned[i] < secActors.Count)
							secPlanned[first + alloc.Assigned[i]] += alloc.Volley[TargetPrioAllocator.Pair(i, alloc.Assigned[i])];
				}

				var next = new List<Actor>(free.Count);
				for (var i = 0; i < free.Count; i++)
				{
					if (alloc.Assigned[i] >= 0)
					{
						st.Plan.Add((free[i], keptActors[alloc.Assigned[i]], alloc.Reason[i]));
						if (ledger)
						{
							var p = TargetPrioAllocator.Pair(i, alloc.Assigned[i]);
							tpLedger.Reserve(st.Seq, free[i].ActorID, alloc.TargetId[alloc.Assigned[i]], alloc.Volley[p], now + alloc.Impact[p]);
							var s = ShooterOf(free[i]);
							s.ResPlan = st.LedgerPlan;
							s.ResTarget = alloc.TargetId[alloc.Assigned[i]];
							s.ResVolley = alloc.Volley[p];
							s.ResOffset = alloc.Impact[p];
						}
					}
					else
						next.Add(free[i]);
				}

				free = next;
			}

			// FOCUS-FIRE P0 (B): the members the plan left free join the best uncovered target inside the longer secondary horizon.
			if (secondary && free.Count > 0 && secActors.Count > 0)
			{
				// The pair quota is checked before any volley is computed: what is left of it after this squad's primary pairs (the admission charge is trued up to them).
				var budget = TargetPrioSecondary.Budget(Math.Max(1, Info.TargetPrioPairQuota), tpPairsUsed, st.AdmitCost, pairs, TpQuotaFairOn);
				var evaluated = PlanSecondary(st, free, budget, table, ledger, now);
				pairs += evaluated;

				// Without the S2 (f) true-up the admission charge stays as it was, so the secondary pairs are charged here; with it LastPairs carries them.
				if (!TpQuotaFairOn)
					tpPairsUsed += evaluated;
			}

			st.LastPairs = pairs;
			if (measure)
				TpVisitNoVolley(st, free);

			// Fable A5 (row tp_ledger only): the ledger work of this visit is charged to the pair quota; off = no charge, the S2 (f) cost.
			if (ledger)
				TpLedgerCharge(ledgerWork);

			TpLog(owner, st, "alloc", targets, covered, partial, pairs, purpose, steps, approximate, ledger ? held : -1);
		}

		/// <summary>
		/// FOCUS-FIRE P0 part B. Puts each free shooter (removed from <paramref name="free"/> when it gets a target) on the best uncovered target it reaches inside
		/// tp.sec_horizon_ticks, never past the target's remaining need (TargetPrioSecondary). At most <paramref name="budget"/> shooter-target pairs get a volley
		/// computed (stable order: free shooters in list order, targets in group order; the rest stay free). Returns the pairs evaluated; the caller charges them to the quota.
		/// </summary>
		int PlanSecondary(TargetPrioSquadState st, List<Actor> free, int budget, BotWeaponModelTable table, bool ledger, int now)
		{
			// An exhausted quota ends the pass before any volley is computed: the free shooters keep the state's own order.
			if (budget <= 0)
				return 0;

			var horizon = TpKnob("tp.sec_horizon_ticks", Info.TargetPrioSecondaryHorizonTicks, 10, 300);
#if CAMEO_DEV_LOGGING
			st.SecondaryWindow = horizon;
#endif
			var targets = tpSecActors;
			var count = Math.Min(free.Count, TargetPrioSecondary.MaxShooters);
			var sec = tpSecondary ??= new TargetPrioSecondary();
			sec.Reset(count, targets.Count);
			for (var j = 0; j < targets.Count; j++)
			{
				sec.TargetId[j] = targets[j].ActorID;
				sec.TargetGroup[j] = tpSecGroup[j];
				sec.Need[j] = tpSecNeed[j];
				sec.Planned[j] = tpSecPlanned[j];
				sec.DistSq[j] = tpSecDist[j];
				tpSecArmor[j] = sec.Need[j] > 0 ? BotUnitProfiles.Get(World.Map.Rules, targets[j].Info, true).Armor : null;
			}

			for (var i = 0; i < count; i++)
			{
				sec.ShooterId[i] = free[i].ActorID;
				sec.PreviousTargetId[i] = st.Ordered.TryGetValue(free[i], out var prev) ? prev.ActorID : 0;
			}

			var cycling = st.Cycling is { Active: true } ? st.Cycling : null;
			var evaluated = 0;
			cycling?.BeginGroup(count);
			for (var i = 0; i < count && evaluated < budget; i++)
			{
				var start = evaluated;
				for (var j = 0; j < targets.Count && evaluated < budget; j++)
				{
					if (sec.Need[j] <= 0)
						continue;

					evaluated++;
					var volley = TpVolley(free[i], targets[j], tpSecArmor[j], horizon, table, out var hit, out _, out var modelled,
						cycling?.Speed(targets[j].ActorID) ?? 0, out var stationary, out _, st);
					if (!modelled || volley <= 0 || (cycling != null && !cycling.Allows(free[i].ActorID, sec.TargetId[j])))
						continue;

					if (cycling != null && volley <= sec.Need[j] - sec.Planned[j])
						cycling.Pair(i, j, stationary, sec.PreviousTargetId[i] == sec.TargetId[j]);

					sec.Volley[TargetPrioSecondary.Pair(i, j)] = volley;
					tpSecImpact[TargetPrioSecondary.Pair(i, j)] = hit;
				}

				cycling?.FilterSecondary(i, sec, evaluated - start);
			}

			sec.Plan();

			// Compact the free list in place: the members that got a target leave it, the rest keep their order.
			var keep = 0;
			for (var i = 0; i < free.Count; i++)
			{
				if (i < count && sec.Assigned[i] >= 0)
				{
					var j = sec.Assigned[i];
					st.Plan.Add((free[i], targets[j], TargetPrioAssignReason.Secondary));
					if (ledger)
					{
						var volley = sec.Volley[TargetPrioSecondary.Pair(i, j)];
						var offset = tpSecImpact[TargetPrioSecondary.Pair(i, j)];
						tpLedger.Reserve(st.Seq, free[i].ActorID, targets[j].ActorID, volley, now + offset);
						var s = ShooterOf(free[i]);
						s.ResPlan = st.LedgerPlan;
						s.ResTarget = targets[j].ActorID;
						s.ResVolley = volley;
						s.ResOffset = offset;
					}
				}
				else
					free[keep++] = free[i];
			}

			free.RemoveRange(keep, free.Count - keep);
			return evaluated;
		}

		// Reused by every secondary pass (the planner is not re-entered): no steady-state garbage.
		readonly List<Actor> tpSecActors = new(TargetPrioSecondary.MaxTargets);
		readonly List<int> tpSecGroup = new(TargetPrioSecondary.MaxTargets);
		readonly List<long> tpSecNeed = new(TargetPrioSecondary.MaxTargets);
		readonly List<long> tpSecPlanned = new(TargetPrioSecondary.MaxTargets);
		readonly List<long> tpSecDist = new(TargetPrioSecondary.MaxTargets);
		readonly string[] tpSecArmor = new string[TargetPrioSecondary.MaxTargets];
		readonly int[] tpSecImpact = new int[TargetPrioSecondary.MaxShooters * TargetPrioSecondary.MaxTargets];
		TargetPrioSecondary tpSecondary;

		void PlanKernel(TargetPrioSquadState st, int horizon, BotWeaponModelTable table)
		{
			// The candidates of the first non-empty group of the purpose (for Main the same set TargetPrioFilter.Keep returns).
			var first = int.MaxValue;
			foreach (var g in st.GroupOf)
				first = Math.Min(first, g);

			var kept = new List<TargetPrioCandidate>();
			for (var k = 0; k < st.Candidates.Count; k++)
				if (st.GroupOf[k] == first)
					kept.Add(st.Candidates[k]);

			TargetPrioFilter.Cap(kept);
			var n = kept.Count;
			var actors = new Actor[n];
			for (var k = 0; k < n; k++)
				foreach (var t in st.Targets)
					if (t.ActorID == kept[k].Id)
					{
						actors[k] = t;
						break;
					}

			var edps = new long[n];
			var overkill = new long[n];
			var dist = new long[n];
			var ids = new uint[n];
			var rules = World.Map.Rules;
			foreach (var m in st.Shooters)
			{
				var own = BotUnitProfiles.Get(rules, m.Info, true);
				for (var k = 0; k < n; k++)
				{
					var t = actors[k];
					var profile = BotUnitProfiles.Get(rules, t.Info, true);
					var volley = TpVolley(m, t, profile.Armor, horizon, table, out _, out _, out _, 0, out _, out _);
					edps[k] = volley <= 0 ? 0 : Math.Max(1, (long)Math.Round(own.DamagePerTickAgainst(profile, true) * 1000, MidpointRounding.AwayFromZero));
					overkill[k] = Math.Max(0, volley - (t.TraitOrDefault<IHealth>()?.HP ?? 0));
					dist[k] = (t.CenterPosition - m.CenterPosition).HorizontalLengthSquared;
					ids[k] = t.ActorID;
				}

				var pick = TargetPrioKernel.Pick(n, edps, overkill, dist, ids);
				if (pick >= 0)
					st.Plan.Add((m, actors[pick], TargetPrioAssignReason.KillSet));
			}
		}

		/// <summary>Decision log (06 section 8; change-only, release-safe: ids and counts of observed actors).</summary>
		void TpLog(SquadCA owner, TargetPrioSquadState st, string mode, int targets, int covered, int partial, int pairs, TargetPrioPurpose purpose,
			int subsetSteps = 0, bool approximate = false, int held = -1)
		{
			if (!DecisionLogOn)
				return;

			// Fable A2: held is -1 while the row tp_ledger is off, so the line and its change key stay as before.
			var free = st.Shooters.Count - st.Plan.Count;
			var summary = mode + ":" + purpose + ":" + st.Shooters.Count + "/" + targets + "/" + covered + "/" + partial + "/" + free + (approximate ? ":approx" : "")
				+ (held >= 0 ? ":held" + held : "");
			if (summary == st.LastSummary)
				return;

			st.LastSummary = summary;
			var line = BotDecisionLine.Begin("decision", World.WorldTick, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "tp_plan")
				.Str("reason", mode)
				.Str("purpose", purpose.ToString().ToLowerInvariant())
				.Int("squad", Squads.IndexOf(owner))
				.Int("shooters", st.Shooters.Count)
				.Int("targets", targets)
				.Int("covered", covered)
				.Int("partial", partial)
				.Int("free", free)
				.Int("pairs", pairs)
				.Int("subset_steps", subsetSteps)
				.Bool("approximate", approximate);
			if (held >= 0)
				line.Int("held", held);

			decisionHub.Decisions.Commit(line);
		}

		/// <summary>FOCUS-FIRE P0 (A): the target's shown health in percent (100 when it has no health trait), for the tp_assign row only.</summary>
		static int TpHpPct(Actor target)
		{
			var health = target.TraitOrDefault<IHealth>();
			return health == null || health.MaxHP <= 0 ? 100 : (int)(100L * health.HP / health.MaxHP);
		}

		/// <summary>One changed assignment (06 section 8): shooter, target, reason (P0 A: plus the two types and the target's health percent).</summary>
		internal void TpLogAssign(Actor member, Actor target, TargetPrioAssignReason reason)
		{
			if (!DecisionLogOn)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", World.WorldTick, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "tp_assign")
				.Str("reason", reason switch
				{
					TargetPrioAssignReason.Finisher => "finisher",
					TargetPrioAssignReason.Partial => "partial",
					TargetPrioAssignReason.Secondary => "secondary",
					_ => "kill_set"
				})
				.Long("shooter", member.ActorID)
				.Long("target", target.ActorID)
				.Str("shooter_type", member.Info.Name)
				.Str("target_type", target.Info.Name)
				.Int("target_hp_pct", TpHpPct(target)));
		}
	}
}
