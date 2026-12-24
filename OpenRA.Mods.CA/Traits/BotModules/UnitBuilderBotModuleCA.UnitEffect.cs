#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// UNIT-EFFECT-01 (row ub_unit_effect, default off; design p0/unit_effect/UNIT_EFFECT_01_DESIGN.md 4b66333a). Per own SCORED unit type this match: D = credited damage value of its own hits on
	// enemies in sight, X = own combat exposure once per 250-tick window per instance. UNIT-FOCUS-01 uses the existing decayed factor
	// and learned centre only on repeats. The role check reads the same evidence, never unit counts or idle production.
	// Fog: no target details or exposure credit from a blind hit. Damage taken by our own units is always observable.
	// The state is transient (every match starts empty = F 1); save/load of it is an open item before the row is armed.
	public partial class UnitBuilderBotModuleCA : INotifyAppliedDamage, INotifyDamage, IBotDecisionFinalRows
	{
		const int UnitEffectExposureWindow = 250;
		const int UnitEffectLastHpCap = 512;
		const int UnitEffectLogInterval = 1500;

		AblationLatch ablateUnitEffect;

		/// <summary>UNIT-EFFECT-01 (row ub_unit_effect; needs the unit roll): the row is on and not ablated.</summary>
		bool UnitEffectOn => UnitRollOn && Info.UnitEffectEnabled && !ablateUnitEffect.Off(player, AblationIds.UbUnitEffect);

		readonly Dictionary<string, UnitEffectEvidence> unitEffect = new(StringComparer.Ordinal);
		readonly Dictionary<string, bool> unitEffectScored = new(StringComparer.Ordinal);
		readonly Dictionary<string, int> unitEffectCost = new(StringComparer.Ordinal);
		readonly Dictionary<uint, int> unitEffectLastHp = new();
		readonly Queue<uint> unitEffectLastHpOrder = new();
		readonly Dictionary<uint, int> unitEffectExposed = new();
		readonly Dictionary<string, int> unitEffectFactor = new(StringComparer.Ordinal);
		readonly Dictionary<string, int> unitEffectCentre = new(StringComparer.Ordinal);
		int[] unitEffectQPow;
		int unitEffectFactorTick = -1;
		// -interval, not int.MinValue: now - int.MinValue wraps negative in int, so the first row would never be written.
		int unitEffectLogTick = -UnitEffectLogInterval;
		IBotUnitEffectCentre[] unitEffectCentres;

		/// <summary>Scored = a key of this bot's UnitsToBuild whose own armaments deal damage, with no heal/repair armament (unless UnitEffectScoreHealers) and no cargo-fire attack. Cached per type.</summary>
		bool UnitEffectScored(string type)
		{
			if (unitEffectScored.TryGetValue(type, out var scored))
				return scored;

			scored = false;
			if (Info.UnitsToBuild != null && Info.UnitsToBuild.ContainsKey(type) && world.Map.Rules.Actors.TryGetValue(type, out var actor))
				scored = UnitEffectScope.Scored(UnitEffectFacts(actor), actor.HasTraitInfo<AttackGarrisonedInfo>(), Info.UnitEffectScoreHealers);

			unitEffectScored[type] = scored;
			return scored;
		}

		/// <summary>One fact per own armament: does its weapon carry a damage warhead with Damage &gt; 0 (deals damage) or &lt; 0 (heals or repairs).</summary>
		public static List<ArmamentFact> UnitEffectFacts(ActorInfo actor)
		{
			var facts = new List<ArmamentFact>();
			foreach (var a in actor.TraitInfos<ArmamentInfo>())
			{
				var damages = false;
				var heals = false;
				if (a.WeaponInfo != null)
				{
					foreach (var w in a.WeaponInfo.Warheads)
					{
						if (w is not DamageWarhead d)
							continue;

						damages |= d.Damage > 0;
						heals |= d.Damage < 0;
					}
				}

				facts.Add(new ArmamentFact(damages, heals));
			}

			return facts;
		}

		int UnitEffectCostOf(ActorInfo actor)
		{
			if (!unitEffectCost.TryGetValue(actor.Name, out var cost))
				unitEffectCost[actor.Name] = cost = actor.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;

			return cost;
		}

		UnitEffectEvidence UnitEffectOf(string type)
		{
			if (!unitEffect.TryGetValue(type, out var e))
				unitEffect[type] = e = new UnitEffectEvidence { LastTick = world.WorldTick };

			unitEffectQPow ??= UnitEffect.QPowTable(Info.UnitEffectDecayPermille);
			UnitEffect.Decay(e, world.WorldTick, unitEffectQPow);
			return e;
		}

		/// <summary>An own scored instance enters combat: its cost is added to X once per exposure window.</summary>
		void UnitEffectExpose(Actor unit)
		{
			var now = world.WorldTick;
			if (unitEffectExposed.TryGetValue(unit.ActorID, out var last) && now - last < UnitEffectExposureWindow)
				return;

			unitEffectExposed[unit.ActorID] = now;
			var cost = (long)UnitEffectCostOf(unit.Info) * 1000;
			var e = UnitEffectOf(unit.Info.Name);
			e.X += cost;
			e.TotalX += cost;
			e.TotalN++;

			// own units that left without a damage event (sold, disposed, captured) would stay here: trim the stale windows when the record grows
			if (unitEffectExposed.Count > 2048)
				foreach (var id in unitEffectExposed.Where(kv => now - kv.Value >= UnitEffectExposureWindow).Select(kv => kv.Key).ToList())
					unitEffectExposed.Remove(id);
		}

		void INotifyAppliedDamage.AppliedDamage(Actor self, Actor damaged, AttackInfo e)
		{
			if (!Info.UnitEffectEnabled || IsTraitDisabled || e.Damage == null || e.Damage.Value <= 0 || !UnitEffectOn)
				return;

			// self = the attacking actor (the engine also calls the attacker's own traits); a capture between fire and hit leaves a hit from another player's unit: skipped
			if (self == null || self.Disposed || self.Owner != player || !UnitEffectScored(self.Info.Name))
				return;

			if (damaged == null || damaged.Disposed || !damaged.IsInWorld || !damaged.CanBeViewedByPlayer(player)
				|| damaged.Owner == null || damaged.Owner.NonCombatant || player.RelationshipWith(damaged.Owner) != PlayerRelationship.Enemy)
				return;

			var health = damaged.TraitOrDefault<IHealth>();
			var victimCost = UnitEffectCostOf(damaged.Info);
			if (health == null || victimCost <= 0)
				return;

			int? before = unitEffectLastHp.TryGetValue(damaged.ActorID, out var hp) ? hp : null;
			var removed = UnitEffect.Removed(e.Damage.Value, health.HP, before, health.MaxHP);
			if (health.HP > 0)
			{
				if (before == null)
					unitEffectLastHpOrder.Enqueue(damaged.ActorID);

				unitEffectLastHp[damaged.ActorID] = health.HP;
				while (unitEffectLastHp.Count > UnitEffectLastHpCap && unitEffectLastHpOrder.Count > 0)
					unitEffectLastHp.Remove(unitEffectLastHpOrder.Dequeue());

				// ids of killed victims stay in the order queue; rebuild it (order kept) when they outnumber the live entries
				if (unitEffectLastHpOrder.Count > 2 * unitEffectLastHp.Count + 64)
				{
					var live = unitEffectLastHpOrder.Where(unitEffectLastHp.ContainsKey).Distinct().ToList();
					unitEffectLastHpOrder.Clear();
					foreach (var id in live)
						unitEffectLastHpOrder.Enqueue(id);
				}
			}
			else
				unitEffectLastHp.Remove(damaged.ActorID);

			UnitEffectExpose(self);
			var value = UnitEffect.DamageValueMilli(removed, victimCost, health.MaxHP);
			var evidence = UnitEffectOf(self.Info.Name);
			evidence.D += value;
			evidence.TotalD += value;
		}

		void INotifyDamage.Damaged(Actor self, AttackInfo e)
		{
			if (!Info.UnitEffectEnabled || IsTraitDisabled || e.Damage == null || e.Damage.Value <= 0 || !UnitEffectOn)
				return;

			// self = the own victim (the engine calls the victim owner's player actor)
			if (self == null || self.Owner != player || !UnitEffectScored(self.Info.Name))
				return;

			if (e.DamageState == DamageState.Dead)
			{
				// a glass cannon that dies in its first window still counts its exposure (zero output counts as zero)
				UnitEffectExpose(self);
#if CAMEO_DEV_LOGGING
				unitEffect[self.Info.Name].LostMilli += (long)UnitEffectCostOf(self.Info) * 1000;
#endif
				unitEffectExposed.Remove(self.ActorID);
				return;
			}

			UnitEffectExpose(self);
		}

		// Derived once per factor refresh. No separate history or update path for roles.
		readonly Dictionary<string, (long Damage, long Exposure)> focusRoles = new(StringComparer.Ordinal);

		string FocusRole(string name) => unitRoles?.PrimaryRoleOf(name) ?? string.Empty;

		Func<double[], double[]> FocusRepeats(Func<double[], double[]> prior, List<ActorInfo> pool, IBotUnitRoles roles,
			Dictionary<string, int> deficits, HashSet<string> missing, int[] countersPct, CounterMixRead mix)
		{
			var terms = new UnitEffect.Repeat[pool.Count];
			for (var i = 0; i < pool.Count; i++)
			{
				var name = pool[i].Name;
				var role = FocusRole(name);
				if (!rollOrdered.Contains(name) || !unitEffect.ContainsKey(name) || !UnitEffectScored(name)
					|| string.IsNullOrEmpty(role)
					|| role is BotUnitRole.Scout or BotUnitRole.Support
					|| missing?.Contains(role) == true
					|| deficits?.GetValueOrDefault(role) > 100 || OwedBoostPct(role, OwedHorizon()) > 0
					|| (roles.ActorRoles.TryGetValue(name, out var tags) && tags.Contains(BotUnitRole.Scout)))
					continue;

				var factor = UnitEffectFactorOf(name);
				var e = unitEffect[name];
				var group = focusRoles.GetValueOrDefault(role);
				var grade = mix.Fresh ? counterMixGrades[i] : countersPct[i];
				var protect = countersPct[i] > 100 || (mix.Fresh && ((grade > 0 && grade == mix.BestScore)
					|| (counters.CounterMixSeenAir && KeepAnswersAir(name, roles))));
				terms[i] = UnitEffect.RepeatTerm(e.D, e.X, group.Damage, group.Exposure, (long)Info.UnitEffectPseudoCost * 1000,
					factor, UnitEffectCentreOf(name), grade, protect);
			}

			return weights =>
			{
				// The floored mean is at least the raw mean. Keep this conservative lower bound even after the lifts.
				var floor = Math.Max(1, UnitRoll.Total(weights) / weights.Length * RollParameters.FloorPct / 100);
				return UnitEffect.Redistribute(prior == null ? weights : prior(weights), terms, floor);
			};
		}

		void IBotDecisionFinalRows.WriteFinalRows(IBotDecisionSink sink, int tick)
		{
#if CAMEO_DEV_LOGGING
			if (unitEffect.Count == 0 || sink?.Enabled != true)
				return;

			foreach (var group in unitEffect.GroupBy(kv => FocusRole(kv.Key)).OrderBy(g => g.Key, StringComparer.Ordinal))
				sink.Commit(BotDecisionLine.Begin("decision", tick, ModuleId).Int("seat", DecisionSeat).Str("topic", "unit_focus_final")
					.Str("role", group.Key).Long("damage_milli", group.Sum(kv => kv.Value.TotalD))
					.Long("exposed_milli", group.Sum(kv => kv.Value.TotalX)).Long("lost_milli", group.Sum(kv => kv.Value.LostMilli)));
#endif
		}

		/// <summary>C_t, read once per type per tick (cleared with the factors; the main target can change between ticks).</summary>
		int UnitEffectCentreOf(string type)
		{
			if (unitEffectCentre.TryGetValue(type, out var c))
				return c;

			unitEffectCentres ??= player.PlayerActor.TraitsImplementing<IBotUnitEffectCentre>().ToArray();
			c = unitEffectCentres.Length == 0 ? UnitEffect.Neutral : Math.Clamp(unitEffectCentres[0].CentrePermille(rollPersonality, type), 500, 2000);
			unitEffectCentre[type] = c;
			return c;
		}

		/// <summary>F_t of every scored type, recomputed once per tick (the first roll of the tick decays all evidence to now; the re-rolls of that tick reuse it).</summary>
		int UnitEffectFactorOf(string type)
		{
			var now = world.WorldTick;
			if (unitEffectFactorTick != now)
			{
				unitEffectFactorTick = now;
				unitEffectFactor.Clear();
				unitEffectCentre.Clear();
				long sumD = 0, sumX = 0;
				unitEffectQPow ??= UnitEffect.QPowTable(Info.UnitEffectDecayPermille);
				focusRoles.Clear();
				foreach (var (name, e) in unitEffect)
				{
					UnitEffect.Decay(e, now, unitEffectQPow);
					sumD += e.D;
					sumX += e.X;
					var role = FocusRole(name);
					var old = focusRoles.GetValueOrDefault(role);
					focusRoles[role] = (old.Damage + e.D, old.Exposure + e.X);
				}

				foreach (var (t, e) in unitEffect)
					unitEffectFactor[t] = UnitEffect.FactorPermille(e.D, e.X, sumD, sumX, Info.UnitEffectGainPct, (long)Info.UnitEffectPseudoCost * 1000, Info.UnitEffectMinPct, Info.UnitEffectMaxPct);

				UnitEffectLog(sumD, sumX);
			}

			return unitEffectFactor.TryGetValue(type, out var f) ? f : UnitEffect.Neutral;
		}

		// DEV log (unit_roll.csv; compiled out of release). Every 1500 ticks per seat: "ub_unit_effect" = top 5 and bottom 5 types by F (type:F:z:w:X), and "ub_unit_effect_total" = the scope keys
		// and the UNdecayed match totals per type (type:TotalD:TotalX:TotalN, milli-credits and the exposure count), the input of tools/ai/unit_effect_exposure.py (LEARN-ALL-02 knobs unit_effect.<type>). The enemy and main-target factions are the public (lobby-visible) ones, as BotFactionView.PublicName; own = the bot's own resolved faction and personality = IBotCurrentPersonality,
		// the same keys LearnAllBotModule reads, so a table is trained under the key it is read with.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void UnitEffectLog(long sumD, long sumX)
		{
#if CAMEO_DEV_LOGGING
			if (!InfantryRejectLogOn)
				return;
#endif

			var now = world.WorldTick;
			if (now - unitEffectLogTick < UnitEffectLogInterval)
				return;

			unitEffectLogTick = now;
			var inv = CultureInfo.InvariantCulture;
			var reference = sumX > 0 ? (double)sumD / sumX : 0;
			string Part(KeyValuePair<string, int> kv)
			{
				var e = unitEffect[kv.Key];
				var z = e.X > 0 && reference > 0 ? Math.Clamp((double)e.D / e.X / reference, 0.25, 4.0) : 1.0;
				var w = (double)e.X / (e.X + Math.Max(1, (long)Info.UnitEffectPseudoCost * 1000));
				return string.Create(inv, $"{kv.Key}:{kv.Value}:{z:0.###}:{w:0.###}:{e.X / 1000}");
			}

			var ordered = unitEffectFactor.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).ToList();
			var top = string.Join("|", ordered.Take(5).Select(Part));
			var bottom = string.Join("|", ordered.AsEnumerable().Reverse().Take(5).Select(Part));
			var seat = Array.IndexOf(world.Players, player);
			RollLog(string.Create(inv, $"{now},{seat},ub_unit_effect,,,top={top};bottom={bottom};ref={reference:0.####}"));

			var enemies = world.Players.Where(p => p != player && !p.NonCombatant && !p.Spectating && player.RelationshipWith(p) == PlayerRelationship.Enemy).Select(p => UnitEffectPublicFaction(p.DisplayFaction));
			var main = player.PlayerActor.TraitsImplementing<IBotMainTargetProvider>().Select(p => p.MainTarget).FirstOrDefault(t => t != null);
			var personality = player.PlayerActor.TraitsImplementing<IBotCurrentPersonality>().FirstEnabledTraitOrDefault()?.CurrentPersonality ?? "";
			var totals = string.Join("|", unitEffect.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => string.Create(inv, $"{kv.Key}:{kv.Value.TotalD}:{kv.Value.TotalX}:{kv.Value.TotalN}")));
			RollLog(string.Create(inv, $"{now},{seat},ub_unit_effect_total,,,own={player.Faction?.InternalName ?? ""};personality={personality};enemies={string.Join("|", enemies)};main={(main == null ? "" : UnitEffectPublicFaction(main.DisplayFaction))};totals={totals}"));
		}

		// The same predicate as OpenRA.Mods.Cameo BotFactionView.PublicName (CA cannot reference Cameo): "" for Random or hidden picks.
		static string UnitEffectPublicFaction(FactionInfo faction) =>
			faction == null || faction.InternalName == null || faction.RandomFactionMembers?.Count > 0 ? "" : faction.InternalName;
	}
}
