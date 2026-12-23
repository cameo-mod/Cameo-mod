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
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// MCV-PROMO-GATE-01 (row mcv_promo_gate_01): the glue of McvPromoGateCA. The MCV half sits in the one MCV admission (McvPaygoAdmitsNow), which both
	// the paygo request step and BuildUnit's MCV deferral read, so every expansion-MCV start path obeys it. The no-yard rebuild is never held (USER rule).
	public partial class UnitBuilderBotModuleCA
	{
		AblationLatch ablateMcvPromoGate;
		bool McvPromoGateOn => switchesActive && Info.McvPromoGate && !ablateMcvPromoGate.Off(player, AblationIds.McvPromoGate01);

		IBotLearnedKnobs mcvGateKnobs;
		IBotMobileStaticValues mcvGateArmy;
		bool mcvGateResolved;
		int mcvGateHeldSince = -1;
#if CAMEO_DEV_LOGGING
		(McvPromoGateCA.Verdict Verdict, bool Army, bool Surplus, int Producers) mcvGateLast = (McvPromoGateCA.Verdict.Open, true, true, -1);
#endif

		/// <summary>
		/// The expansion-MCV leg of the admission (row on, a construction yard stands): the army is at the learned floor and a factory is spare, or the hold has
		/// lasted the learned max hold (one MCV may start). True = admitted.
		/// </summary>
		bool McvGateAdmits(string name)
		{
			PromoKnobs(); // resolves the knobs and the army provider once

			var now = world.WorldTick;

			// The army leg: the mobile army value against the upgrade gate's learned floor (Orchestrator Q2: the same knob, no new one).
			var applies = mcvGateArmy != null && mcvGateArmy.IsTraitEnabled();
			var measured = applies && MobileStaticRatioCA.MeasureUsable(mcvGateArmy.HasSnapshot, mcvGateArmy.SnapshotTick, now);
			var floor = RefineryLearn.Resolve(mcvGateKnobs, "ub.upg_army_floor", Info.UpgradeGateArmyFloor, 0, UpgradeGateArmyFloorMax);
			var army = McvPromoGateCA.ArmyAtFloor(applies, measured, measured ? mcvGateArmy.MobileValue : 0, floor);

			// The factory leg: the own enabled queues that can build this MCV now; one producer counts as spare while the MCV can take a place in
			// it, the question the start itself asks (MCV_REQUEST_STARVED_01): a free slot, or a serial queue whose running item ends before the next pass. mcv_topup_slot_01 off = nothing queued.
			var producers = 0;
			var onlyFree = false;
			foreach (var pair in AIUtils.SharedQueues(world))
			{
				var queue = pair.Trait;
				if (pair.Actor.Owner != player || !queue.Enabled || !queue.BuildableItems().Any(b => b.Name == name))
					continue;

				producers++;
				onlyFree = McvTopUpOn ? PaygoFreeSlots(queue) > 0 || McvTopUpFree(queue) : !queue.AllQueued().Any();
			}

			var surplus = McvPromoGateCA.SurplusFactory(producers, onlyFree);
			var maxHold = RefineryLearn.Resolve(mcvGateKnobs, McvPromoGateCA.MaxHoldKnob, Info.McvGateMaxHoldTicks, McvPromoGateCA.MinMaxHold, McvPromoGateCA.MaxMaxHold);

			// The hold clock ends once an MCV started after it began; it counts only held time.
			mcvGateHeldSince = McvPromoGateCA.HeldSince(mcvGateHeldSince, mcvStartTick, now, false);
			var verdict = McvPromoGateCA.Admit(army, surplus, mcvGateHeldSince, now, maxHold);
			if (verdict == McvPromoGateCA.Verdict.Open)
				mcvGateHeldSince = -1;
			else if (verdict == McvPromoGateCA.Verdict.Held && mcvGateHeldSince < 0)
				mcvGateHeldSince = now;

			McvGateRow(verdict, army, surplus, producers, floor, measured ? mcvGateArmy.MobileValue : -1, maxHold);
			return verdict != McvPromoGateCA.Verdict.Held;
		}

		// ---- Promotion half (ServeUpgradeQueues) ----

		// The unlock index, built once at load (Created): prerequisite key -> the buildable actors outside the upgrade-service queues that require it.
		// Null while the row is off in the rules (nothing is read then).
		Dictionary<string, List<ActorInfo>> promoUnlockIndex;
		readonly Dictionary<string, ActorInfo[]> promoUnlocked = new(StringComparer.Ordinal);
		readonly Dictionary<Actor, IBotProductionPoints> promoSpenders = new(); // bounded: pruned of dead producers above PromoSpenderCacheBound (Orchestrator 12-18 memory rule)
		const int PromoSpenderCacheBound = 32;
		readonly Dictionary<(ActorInfo Actor, string Type), bool> promoProduces = new(); // bounded by the rules: (actor type, queue type)
		readonly HashSet<string> promoCommittedNames = new(StringComparer.Ordinal);
		readonly HashSet<string> promoPointQueueTypes = new(StringComparer.Ordinal);
		Dictionary<string, Dictionary<string, int>> promoMixThisVisit;
		int promoBudget = -1; // per visit: -1 = not read yet
		int promoHeldSince = -1;
		bool promoHeldThisVisit;
#if CAMEO_DEV_LOGGING
		(int Points, int Committed, int Held, int Admitted, bool Exit) promoLast = (-1, -1, -1, -1, false);
#endif

		/// <summary>At load: index every buildable actor that the upgrade service does not serve by the prerequisites it needs ("~x" as x, negations skipped).</summary>
		void PromoGateIndex(Ruleset rules)
		{
			promoUnlockIndex = new Dictionary<string, List<ActorInfo>>(StringComparer.OrdinalIgnoreCase);
			foreach (var a in rules.Actors.Values)
			{
				var buildables = a.TraitInfos<BuildableInfo>();
				if (buildables.Count == 0 || ServedByUpgradeService(a))
					continue;

				foreach (var bi in buildables)
					foreach (var prerequisite in bi.Prerequisites)
					{
						var key = McvPromoGateCA.PrerequisiteKey(prerequisite);
						if (key == null)
							continue;

						if (!promoUnlockIndex.TryGetValue(key, out var list))
							promoUnlockIndex[key] = list = new List<ActorInfo>();

						if (!list.Contains(a))
							list.Add(a);
					}
			}
		}

		/// <summary>The point read seam of the queue's producer actor, or null when its items spend no points (cached per actor; rules are static).</summary>
		IBotProductionPoints PromoSpender(ProductionQueue queue)
		{
			// TECH-UPGRADE-01: a point is charged when the actor carrying the trait produces, so a queue is a point queue only when that actor itself
			// produces the queue's type. The player actor produces Promotions only: its upgrade, research and add-on items are built by buildings.
			if (!promoProduces.TryGetValue((queue.Actor.Info, queue.Info.Type), out var produces))
				promoProduces[(queue.Actor.Info, queue.Info.Type)] = produces = queue.Actor.Info.TraitInfos<ProductionInfo>().Any(p => p.Produces.Contains(queue.Info.Type));

			if (!produces)
				return null;

			if (promoSpenders.TryGetValue(queue.Actor, out var spender))
				return spender;

			if (promoSpenders.Count >= PromoSpenderCacheBound)
			{
				foreach (var gone in promoSpenders.Keys.Where(a => a.IsDead || a.Disposed || a.Owner != player).ToList())
					promoSpenders.Remove(gone);

				if (promoSpenders.Count >= PromoSpenderCacheBound)
					promoSpenders.Clear(); // still full of live producers: start over (a re-read is one trait lookup per queue)
			}

			promoSpenders[queue.Actor] = spender = queue.Actor.TraitsImplementing<IBotProductionPoints>().FirstOrDefault();
			return spender;
		}

		/// <summary>Start of a service visit: the per-visit facts are read again when first needed.</summary>
		void PromoVisitBegin()
		{
			promoBudget = -1;
			promoMixThisVisit = null;
			promoHeldThisVisit = false;
		}

		/// <summary>
		/// End of a service visit (Sonnet F2, 5c2a3c23): the hold clock counts only visits in which a point item was held. A visit that held nothing (the held
		/// unlock vanished, a producer came up, no free point) ends it, so a stale clock never exits a later hold at once. Per visit, not per queue (no oscillation).
		/// </summary>
		void PromoVisitEnd()
		{
			if (!promoHeldThisVisit)
				promoHeldSince = -1;
		}

		/// <summary>
		/// The points free for new point items this visit (one pool per player): the points held minus the point items queued in any point queue, and the
		/// ordered ones that no queue has shown yet. Read once per visit, lowered by each start of the visit.
		/// </summary>
		int PromoBudget(IBotProductionPoints spender)
		{
			if (promoBudget >= 0)
				return promoBudget;

			promoCommittedNames.Clear();
			promoPointQueueTypes.Clear();
			foreach (var category in Info.UpgradeServiceQueues)
				foreach (var queue in AIUtils.FindQueues(player, category))
				{
					var s = PromoSpender(queue);
					if (s == null)
						continue;

					promoPointQueueTypes.Add(queue.Info.Type);
					foreach (var queued in queue.AllQueued())
						if (s.Spends(queued.Item))
							promoCommittedNames.Add(queued.Item);
				}

			foreach (var name in upgradeDone.PendingNames)
				if (!promoCommittedNames.Contains(name) && upgradeDone.IsUnseen(name) && spender.Spends(name)
					&& world.Map.Rules.Actors.TryGetValue(name, out var info)
					&& info.TraitInfos<BuildableInfo>().Any(bi => bi.Queue.Any(promoPointQueueTypes.Contains)))
					promoCommittedNames.Add(name);

			promoBudget = McvPromoGateCA.PointBudget(spender.Points, promoCommittedNames.Count);
			return promoBudget;
		}

		/// <summary>A point item was ordered this visit: it holds one point from now on.</summary>
		void PromoStarted()
		{
			if (promoBudget > 0)
				promoBudget--;

			promoHeldSince = -1;
		}

		/// <summary>
		/// Ruling A for one point item: whether it unlocks any buildable unit, whether an own enabled producer of one of them stands, and the summed army-mix
		/// weight of the unlocked units that have a standing producer (higher goes first).
		/// </summary>
		(bool UnlocksUnits, bool ProducerStands, int Weight) PromoUnlockFacts(string itemName)
		{
			if (!promoUnlocked.TryGetValue(itemName, out var units))
			{
				var found = new List<ActorInfo>();
				if (promoUnlockIndex != null)
					foreach (var grant in UpgradeGrantsOf(itemName))
						if (promoUnlockIndex.TryGetValue(grant, out var list))
							foreach (var a in list)
								if (!found.Contains(a))
									found.Add(a);

				promoUnlocked[itemName] = units = found.ToArray();
			}

			var stands = false;
			var weight = 0;
			foreach (var unit in units)
			{
				var best = -1;
				foreach (var bi in unit.TraitInfos<BuildableInfo>())
					foreach (var queueType in bi.Queue)
					{
						if (!AIUtils.FindQueues(player, queueType).Any())
							continue;

						stands = true;
						promoMixThisVisit ??= new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
						if (!promoMixThisVisit.TryGetValue(queueType, out var mix))
							promoMixThisVisit[queueType] = mix = GetUnitsToBuildForCategory(queueType);

						best = Math.Max(best, mix != null && mix.TryGetValue(unit.Name, out var w) ? Math.Max(w, 0) : 0);
					}

				if (best > 0)
					weight += best;
			}

			return (units.Length > 0, stands, weight);
		}

		/// <summary>The per-item verdict of ruling A against the shared hold clock; the learned max hold is the exit.</summary>
		McvPromoGateCA.Verdict PromoUnlockVerdict(string itemName, out int weight)
		{
			var (unlocks, stands, w) = PromoUnlockFacts(itemName);
			weight = w;
			var maxHold = RefineryLearn.Resolve(PromoKnobs(), McvPromoGateCA.MaxHoldKnob, Info.McvGateMaxHoldTicks, McvPromoGateCA.MinMaxHold, McvPromoGateCA.MaxMaxHold);
			return McvPromoGateCA.UnlockAdmit(unlocks, stands, promoHeldSince, world.WorldTick, maxHold);
		}

		IBotLearnedKnobs PromoKnobs()
		{
			if (!mcvGateResolved)
			{
				mcvGateResolved = true;
				mcvGateKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				mcvGateArmy = player.PlayerActor.TraitsImplementing<IBotMobileStaticValues>().FirstOrDefault();
			}

			return mcvGateKnobs;
		}

		/// <summary>End of one point queue's pass: a held item with nothing started starts the hold clock (a start already reset it).</summary>
		void PromoQueueEnd(int points, int held, int admitted, bool exitUsed)
		{
			promoHeldThisVisit |= held > 0;
			if (held > 0 && admitted == 0 && promoHeldSince < 0)
				promoHeldSince = world.WorldTick;

			PromoGateRow(points, promoCommittedNames.Count, held, admitted, exitUsed);
		}

		// DEV only: one decision line per change of the promotion facts of a point queue's pass.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void PromoGateRow(int points, int committed, int held, int admitted, bool exitUsed)
		{
#if CAMEO_DEV_LOGGING
			var now = (points, committed, held, admitted, exitUsed);
			if (now == promoLast || decisionHub?.Decisions.Enabled != true)
				return;

			promoLast = now;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "unit_builder")
				.Int("seat", Array.IndexOf(world.Players, player))
				.Str("decision", "promo_gate")
				.Int("points", points)
				.Int("committed", committed)
				.Int("held", held)
				.Int("admitted", admitted)
				.Bool("exit", exitUsed)
				.Int("held_since", promoHeldSince));
#endif
		}

		// DEV only: one decision line per change of the verdict or its legs.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void McvGateRow(McvPromoGateCA.Verdict verdict, bool army, bool surplus, int producers, int floor, long armyValue, int maxHold)
		{
#if CAMEO_DEV_LOGGING
			var now = (verdict, army, surplus, producers);
			if (now == mcvGateLast || decisionHub?.Decisions.Enabled != true)
				return;

			mcvGateLast = now;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "unit_builder")
				.Int("seat", Array.IndexOf(world.Players, player))
				.Str("decision", "mcv_gate")
				.Str("verdict", verdict == McvPromoGateCA.Verdict.Open ? "open" : verdict == McvPromoGateCA.Verdict.Exit ? "exit" : "held")
				.Bool("army_at_floor", army)
				.Long("army_value", armyValue)
				.Int("army_floor", floor)
				.Bool("surplus_factory", surplus)
				.Int("producers", producers)
				.Int("held_since", mcvGateHeldSince)
				.Int("max_hold", maxHold));
#endif
		}
	}
}
