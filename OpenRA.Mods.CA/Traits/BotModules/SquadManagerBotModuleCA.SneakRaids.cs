#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.GameRules;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string SneakRaidsMore = "sneak_raids_more_01";
	}

	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("Repeat economy raids with fast or cloaked ground units inside the shared harassment cap.")]
		public readonly bool SneakRaidsMore = false;
	}

	public partial class SquadManagerBotModuleCA : INotifyAppliedDamage
	{
		AblationLatch ablateMoreRaids;

		internal (int Minutes, int Wanted, int Capped, int Minimum) RaidSizeAt(int tick, int budget, int minimum, long headroom)
		{
			if (!pressureKnobsSearched)
			{
				pressureKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				pressureKnobsSearched = true;
			}

			return TankSneak.RaidGrowth(tick, budget, minimum,
				RefineryLearn.Resolve(pressureKnobs, "raid.growth_pct_per_min", 10, 0, 50), headroom);
		}

		internal long WholeRaidArmy(Actor candidate, out long raiding)
		{
			long total = 0;
			raiding = 0;
			var counted = candidate == null;
			foreach (var u in unitsHangingAroundTheBase)
			{
				total += UnitValue(u.Actor);
				counted |= u.Actor == candidate;
			}

			foreach (var group in Squads)
			{
				if (group.Type == SquadCAType.Support)
					continue;

				var value = SquadValueOf(group);
				total += value;
				if (ArmySquadKindOf(group.Type) == ArmySquadKind.Raid)
					raiding += value;
				if (!counted)
					foreach (var u in group.Units)
						counted |= u.Actor == candidate;
			}

			return counted ? total : total + UnitValue(candidate);
		}

		bool CheckRaidLeg(CPos from, CPos to, CPos destination, int bar, ref int legThreat)
		{
			var site = TankSneakExposure(destination);
			legThreat = 0;
			var steps = Math.Max(1, Math.Max(Math.Abs(to.X - from.X), Math.Abs(to.Y - from.Y)));
			for (var i = 1; i <= steps; i++)
			{
				var cell = new CPos(from.X + (to.X - from.X) * i / steps, from.Y + (to.Y - from.Y) * i / steps);
				if (!World.Map.Contains(cell))
					return false;

				legThreat = Math.Max(legThreat, TankSneakExposure(cell));
			}

			return TankSneak.LegSafe(legThreat, site, bar);
		}

		bool QuietRaidAnchor(Actor leader, CPos? avoid, CPos? skip, int bar, HashSet<CPos> triedAnchors,
			ref int legThreat, out CPos chosen, int limit = 3)
		{
			var count = 0;
			Span<(int Threat, int Distance, CPos Cell)> picks = stackalloc (int, int, CPos)[3];
			var map = World.Map;
			var b = map.Bounds;
			var mobile = leader.TraitOrDefault<Mobile>();
			foreach (var p in TankSneak.Ring(b.Left, b.Top, b.Right - 1, b.Bottom - 1,
				Math.Max(1, Info.TankSneakRingInset), Math.Max(2, Info.TankSneakRingStep)))
			{
				var cell = new CPos(p.X, p.Y);
				if (!map.Contains(cell) || (mobile != null && mobile.Locomotor.MovementCostForCell(cell) == PathGraph.MovementCostForUnreachableCell))
					continue;

				if (cell == skip || (!avoid.HasValue && triedAnchors?.Contains(cell) == true))
					continue;

				var delta = cell - leader.Location;
				if (avoid is CPos centre)
				{
					var away = centre - leader.Location;
					if ((long)delta.X * away.X + (long)delta.Y * away.Y >= 0)
						continue;
				}

				var t = TankSneakExposure(cell);
				if (t > bar)
					continue;

				var d = delta.LengthSquared;
				var i = count;
				while (i > 0 && d < picks[i - 1].Distance)
				{
					if (i < limit)
						picks[i] = picks[i - 1];
					i--;
				}

				if (i < limit)
				{
					picks[i] = (t, d, cell);
					count = Math.Min(limit, count + 1);
				}
			}

			if (count == 0 && !avoid.HasValue)
				triedAnchors?.Clear();

			var best = int.MaxValue;
			chosen = leader.Location;
			for (var i = 0; i < count; i++)
			{
				var candidate = picks[i].Cell;
				if (!avoid.HasValue)
					triedAnchors?.Add(candidate);
				if (picks[i].Threat < best && CheckRaidLeg(leader.Location, candidate, candidate, bar, ref legThreat))
				{
					best = picks[i].Threat;
					chosen = candidate;
				}
			}
			return best != int.MaxValue;
		}

		bool MoreRaidsOn => Info.SneakRaidsMore && !ablateMoreRaids.Off(Player, AblationIds.SneakRaidsMore);

#if !CAMEO_DEV_LOGGING
		void INotifyAppliedDamage.AppliedDamage(Actor self, Actor damaged, AttackInfo e)
		{
			tankSneakPlay?.ObserveRaidHit(self, damaged, e);
		}
#endif

		// Share immutable type facts across seats on this ruleset. No player or world in the cache.
		readonly record struct RaidStats(int Speed, int Cloak, int Damage, int Cost);

		static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Ruleset, Dictionary<ActorInfo, RaidStats>> RaidFacts = new();

		static Dictionary<ActorInfo, RaidStats> BuildRaidFacts(Ruleset rules)
		{
			var targets = new List<BotUnitProfile>();
			foreach (var ai in rules.Actors.Values)
			{
				if (!ai.HasTraitInfo<HarvesterInfo>() && !ai.HasTraitInfo<RefineryInfo>())
					continue;

				var t = BotUnitProfiles.Get(rules, ai);
				if (!targets.Any(p => p.Armor == t.Armor && p.TargetTypes.Equals(t.TargetTypes)))
					targets.Add(t);
			}

			var result = new Dictionary<ActorInfo, RaidStats>();
			foreach (var ai in rules.Actors.Values)
			{
				var speed = ai.TraitInfoOrDefault<MobileInfo>()?.Speed ?? 0;
				if (speed <= 0 || !ai.HasTraitInfo<BuildableInfo>() || !ai.HasTraitInfo<AttackBaseInfo>() ||
					ai.HasTraitInfo<AircraftInfo>() || ai.HasTraitInfo<HarvesterInfo>() || ai.HasTraitInfo<BuildingInfo>() || TankSneakCost(ai) <= 0)
					continue;

				var p = BotUnitProfiles.Get(rules, ai);
				double sum = 0;
				foreach (var t in targets)
					sum += p.DamagePerTickAgainst(t);

				// Equal weight per distinct armour/target mask. Fixed ticks per second cancels in normalization.
				if (sum > 0)
					result.Add(ai, new RaidStats(speed, ai.HasTraitInfo<CloakInfo>() ? 1000 : 0,
						(int)Math.Clamp(sum * 1000 / targets.Count, 1, int.MaxValue), TankSneakCost(ai)));
			}

			return result;
		}

		sealed partial class TankSneakPlay
		{
			Dictionary<ActorInfo, RaidStats> facts;
			Dictionary<ActorInfo, int> scores;
			HashSet<uint> raidSites;
			ActorInfo choice;
#if CAMEO_DEV_LOGGING
			RaidStats parts;
			int siteThreat;
			string siteKind;
			int run;
#endif
			int floor;
			int minUnits;
			int required;
			(int Minutes, int Wanted, int Capped, int Minimum) growth;
			int bar;
			int outpostCells;
			int nextRaid;
			int retryWait;
			long raidValue;
			long cap;
			bool repeat;
			bool aborted;
			bool outpost;
			int legThreat;
			string returnReason;
			bool switched;
			bool forward;
			bool blocked;
			long returnDeadline;
			int blockedAt = -1;
			HashSet<CPos> triedAnchors;
			CPos? fallback;
			bool lastAnchor;
			bool noAnchor;
			CPos escape;

			public void PrepareRoles()
			{
				if (facts != null)
					return;

				facts = RaidFacts.GetValue(m.World.Map.Rules, BuildRaidFacts);
				scores = new Dictionary<ActorInfo, int>();
				raidSites = new HashSet<uint>();
			}

			public void ObserveRaidHit(Actor self, Actor damaged, AttackInfo e)
			{
				if (!repeat || startValue == 0 || e == null || e.DamageState != DamageState.Dead ||
					e.Damage is not { Value: > 0 } || self.Owner != m.Player || !ids.Contains(self.ActorID) ||
					!m.pressureSquads.TryGetValue(Id, out var group) || !m.Members.Contains(self, group.Units) ||
					damaged == null || damaged.Disposed || !damaged.CanBeViewedByPlayer(m.Player) ||
					damaged.Owner == null || m.Player.RelationshipWith(damaged.Owner) != PlayerRelationship.Enemy ||
					!raidSites.Contains(damaged.ActorID))
					return;

				m.PressureDamageRecord.Credit(damaged.ActorID, Id, TankSneakCost(damaged.Info), payoff);
			}

			bool Candidate(ActorInfo ai) => facts.ContainsKey(ai) && !m.Info.NavalUnitsTypes.Contains(ai.Name) && !m.Info.SupportUnitTypes.Contains(ai.Name)
				&& !m.Info.ExcludeFromSquadsTypes.Contains(ai.Name) && ai.TraitInfoOrDefault<MobileInfo>().Locomotor != "naval";

			int WantRaid(in PressureView view)
			{
				if (view.Tick < nextRaid || m.Census == null)
					return 0;

				nextRaid = view.Tick + TankSneakPickIntervalTicks;
				bar = Knob("raid.target_threat_bar", 1000, 0, 4000);
				var weak = false;
				foreach (var site in m.RaidObservedEconomy())
					if ((site.Harvester || site.Refinery) && m.TankSneakExposure(site.Location) <= bar)
					{
						weak = true;
						break;
					}

				if (!weak)
				{
					if (m.DecisionLogOn)
						m.TankSneakRow("refused", 0, 0, default, "no_weak_target");
					return 0;
				}

				PrepareRoles();
				var candidates = m.censusScratch;
				candidates.Clear();
				if (m.Census.TryCandidates(Candidate, candidates) == ProductionCensusState.Unavailable || candidates.Count == 0)
					return 0;

				var max = new RaidStats();
				foreach (var c in candidates)
				{
					var s = facts[c.Item];
					max = new RaidStats(Math.Max(max.Speed, s.Speed), 1000, Math.Max(max.Damage, s.Damage), Math.Max(max.Cost, s.Cost));
				}

				var speed = Knob("raid.unit_w_speed", 300, 0, 1000);
				var cloak = Knob("raid.unit_w_cloak", 300, 0, 1000);
				var damage = Knob("raid.unit_w_damage", 300, 0, 1000);
				var cost = Knob("raid.unit_w_cost", 100, 0, 1000);
				floor = Knob("raid.unit_score_floor", 100, 0, 900);
				minUnits = Knob("ts.min_units", 3, 3, 8);
				required = Knob(TankSneakBudgetKnob, m.Info.TankSneakBudget, 1200, 4000);
				scores.Clear();
				choice = null;
				UnderCap(0);
				growth = m.RaidSizeAt(view.Tick, required, minUnits, cap - raidValue);
				minUnits = growth.Minimum;
				var available = Math.Max(0, Math.Min(m.pressureLedger.Free, cap - raidValue));
				var feasible = false;
				var best = int.MinValue;
				foreach (var c in candidates)
				{
					var s = facts[c.Item];
					var scaled = new RaidStats(TankSneak.Scale(s.Speed, max.Speed), s.Cloak,
						TankSneak.Scale(s.Damage, max.Damage), TankSneak.Scale(s.Cost, max.Cost));
					var score = (scaled.Speed * speed + scaled.Cloak * cloak + scaled.Damage * damage - scaled.Cost * cost) / 1000;
					scores[c.Item] = score;
					var room = raidValue == 0 ? Math.Min(m.pressureLedger.Free, Math.Max(cap, m.RaidCapFloorValue(s.Cost))) : available;
					var fits = (long)minUnits * s.Cost <= room;
					if (score < floor || (!fits && feasible) || (fits == feasible &&
						(score < best || (score == best && string.CompareOrdinal(c.Item.Name, choice.Name) >= 0))))
						continue;

					feasible = fits;
					best = score;
					choice = c.Item;
#if CAMEO_DEV_LOGGING
					parts = scaled;
#endif
				}

				if (choice == null)
					return 0;

				var price = facts[choice].Cost;
				UnderCap(0);
				growth.Capped = (int)Math.Clamp(cap - raidValue, 0L, (long)growth.Wanted);
				available = Math.Max(0, Math.Min(m.pressureLedger.Free, cap - raidValue));
				required = (int)Math.Min(growth.Capped, available / price * price);
				return TankSneak.RaidGrant(required, minUnits, price);
			}

			bool UnderCap(long extra)
			{
				var total = m.WholeRaidArmy(null, out raidValue);
				cap = ArmyPlanCA.HarassCap(total, Math.Clamp(m.Info.HarassCapPercent, 1, 25));
				if (choice != null && raidValue == (repeat ? PresentValue() : 0))
					cap = Math.Max(cap, m.RaidCapFloorValue(facts[choice].Cost));
				return raidValue + extra <= cap;
			}

			bool StartRaid(in PressureView view, int grant)
			{
				var wanted = TankSneak.RaidGrant(required, minUnits, facts[choice].Cost);
				if (!UnderCap(wanted) || grant < wanted)
				{
					Report("refused", "none", raidValue + wanted > cap ? "harass_cap" : "grant");
					return false;
				}

				repeat = true;
#if CAMEO_DEV_LOGGING
				run++;
#endif
				budget = grant;
				payoff = new PressurePayoff { StartTick = view.Tick };
				startTick = view.Tick;
				bar = Knob("raid.target_threat_bar", 1000, 0, 4000);
				outpostCells = Knob("raid.outpost_min_cells", 20, 1, 100);
				stage = TankSneak.Stage.Forming;
				Report("form", "allowed");
				return true;
			}

			// The director still owns the lease, pool and grant. Reserve only the missing minimum.
			public bool AcceptRaidUnit(Actor a, long room, int picked)
			{
				if (!repeat)
					return true;

				if (!scores.TryGetValue(a.Info, out var score) || score < floor)
					return false;

				if (TankSneak.RaidReady(ids.Count + picked, budget - room, minUnits, required, facts[choice].Cost, budget))
					return false;

				var left = room - m.UnitValue(a);
				var need = Math.Max(0, minUnits - ids.Count - picked - 1);
				return left >= (long)need * facts[choice].Cost;
			}

			void RaidTick(in PressureView view, IPressureContext ctx)
			{
				var now = view.Tick;
				if (hitRun)
					ForgetHandedOver();

				PruneIds(ctx);
				if (stage == TankSneak.Stage.Forming)
				{
					var cost = facts[choice].Cost;
					var before = PresentValue();
					var ready = TankSneak.RaidReady(ids.Count, before, minUnits, required, cost, budget);
					if (!UnderCap(ready ? 0 : Math.Max(0, budget - before)))
					{
						if (now - startTick > m.Info.TankSneakFormTimeoutTicks)
							End(now, ctx, "form_timeout");
						return;
					}

					if (!ready)
					{
						var ask = Math.Max(minUnits - ids.Count, TankSneak.Demand(before, required, cost, 0));
						foreach (var id in ctx.Claim(Id, PressureUnitCategory.Any, ask, 0))
							if (!ids.Contains(id))
								ids.Add(id);
					}

					var present = PresentValue();
					var count = TankSneak.RaidReady(ids.Count, present, minUnits, required, cost, budget) ? 0 :
						Math.Max(minUnits - ids.Count, TankSneak.Demand(present, required, cost, 0));
					if (count > 0)
					{
						readyTick = -1;
						var requester = UnitBuilderPick.First(m.unitRequesters, choice);
						if (requester != null && m.pressureBot != null)
						{
							var asked = requester.RequestedProductionCount(m.pressureBot, choice.Name) + m.CensusInFlight(choice.Name);
							for (var i = asked; i < count; i++)
								requester.RequestUnitProduction(m.pressureBot, choice.Name);
						}
					}
					else
					{
						if (readyTick < 0)
							readyTick = now;
						if (TankSneak.LaunchDue(now, readyTick, Knob(TankSneakLaunchDelayKnob, m.Info.TankSneakLaunchDelayTicks, 0, 900)))
						{
							var first = Leader();
							if (first == null || !WeakSite(ctx, first.Location))
							{
								End(now, ctx, "no_weak_target");
								return;
							}

							startValue = present;
							payoff.CreditsSpent = (int)Math.Min(int.MaxValue, present);
							hitRun = m.HitRunOn;
							if (hitRun)
								StartStrike();
							BeginArc(now, ctx, first);
							travelDeadline = now + 2L * Math.Max(1, m.Info.TankSneakLegTimeoutTicks) * (route.Count + 2L) + m.Info.TankSneakHuntTicks;
							return;
						}
					}

					if (now - startTick > m.Info.TankSneakFormTimeoutTicks)
						End(now, ctx, "form_timeout");
					return;
				}

				var leader = Leader();
				if (leader == null)
				{
					End(now, ctx, "all_lost");
					return;
				}

				if (hitRun && !retreating && HitGuard(now, ctx, leader))
					return;

				if (!hitRun && !retreating && TankSneak.AbortDue(PresentValue(), startValue,
					Knob(TankSneakAbortRatioKnob, m.Info.TankSneakAbortRatioPct, 10, 80), m.TankSneakExposure(leader.Location), 100))
				{
					aborted = true;
					Return(now, ctx, leader, "abort");
					return;
				}

				if (retreating && (lastAnchor || (blockedAt < 0 ? now >= returnDeadline : now - blockedAt >= 900)))
				{
					FinishReturn(now, ctx, leader);
					return;
				}

				if (!retreating && now >= travelDeadline)
				{
					Return(now, ctx, leader, "travel_deadline");
					return;
				}

				if (stage == TankSneak.Stage.Hunt)
				{
					if (now - huntStart > m.Info.TankSneakHuntTicks)
						Return(now, ctx, leader, "hunt_expired");
					else if (now >= nextOrderTick)
					{
						nextOrderTick = now + 75;
						if (!WeakSite(ctx, leader.Location))
							Return(now, ctx, leader, "no_weak_target");
						else if (CheckLeg(leader.Location, destination))
						{
							Report("target", "none");
							ctx.Move(Id, ids, destination, true);
						}
						else
							BeginArc(now, ctx, leader);
					}

					return;
				}

				if (blocked)
				{
					if (now >= nextOrderTick)
					{
						BeginArc(now, ctx, leader);
						if (!blocked)
						{
							returnDeadline += now - blockedAt;
							blockedAt = -1;
							fallback = null;
							triedAnchors?.Clear();
						}
					}
					else if (!fallback.HasValue && QuietAnchor(leader, null, out var spot))
						fallback = spot;
					return;
				}

				var next = route[legIndex];
				var arrive = Math.Max(2, m.Info.TankSneakArriveCells);
				if ((leader.Location - next).LengthSquared > arrive * arrive)
				{
					if (now - legTick > m.Info.TankSneakLegTimeoutTicks)
						Divert(now, ctx, leader);
					return;
				}

				if (legIndex + 1 < route.Count)
				{
					legIndex++;
					SendLeg(now, ctx, leader);
				}
				else if (retreating)
				{
					foreach (var unit in Held())
						if ((unit.Location - destination).LengthSquared > 100)
						{
							if (now >= nextOrderTick)
							{
								nextOrderTick = now + 75;
								if (CheckLeg(unit.Location, destination))
									ctx.Move(Id, ids, destination, false);
								else
									Divert(now, ctx, unit);
							}

							return;
						}

					End(now, ctx, returnReason);
				}
				else if (m.TankSneakExposure(destination) > bar)
					Return(now, ctx, leader, "site_threat");
				else
				{
					stage = TankSneak.Stage.Hunt;
					huntStart = now;
					Report("hunt", "none");
				}
			}

			bool WeakSite(IPressureContext ctx, CPos from, HitAndRun.Rules? resume = null)
			{
				var best = int.MaxValue;
				var found = false;
				var ceiling = (long)bar;
				if (resume is HitAndRun.Rules policy)
					ceiling = Math.Min(ceiling, PresentValue() * policy.Return / 100);
				else if (stage == TankSneak.Stage.Forming && m.HitRunOn)
					ceiling = Math.Min(ceiling, PresentValue() * m.HitRules().Fight / 100);
				var sites = ctx.ObservedEconomy();
				for (var i = 0; i < sites.Count; i++)
				{
					var site = sites[i];
					raidSites.Add(site.ActorId);
					var cell = site.Location;
					var value = m.TankSneakExposure(cell);
					if (value > ceiling)
						continue;

					var remote = true;
					foreach (var start in m.InfantryRushStarts())
						if ((start - cell).LengthSquared <= outpostCells * outpostCells)
						{
							remote = false;
							break;
						}

					var d = (from - cell).LengthSquared;
					if (found && (remote != outpost ? !remote : d > best || (d == best && site.ActorId >= targetId)))
						continue;

					found = true;
					best = d;
					outpost = remote;
					targetId = site.ActorId;
					destination = cell;
#if CAMEO_DEV_LOGGING
					siteThreat = value;
					siteKind = site.Kind == PressureSiteKind.EnemyHarvester ? "harvester" : "refinery";
#endif
				}

				return found;
			}

			// Check the straight leg, not a second pathfinder. Always include the destination.
			bool CheckLeg(CPos from, CPos to) =>
				m.CheckRaidLeg(from, to, destination, bar, ref legThreat);

			void LayArc(Actor leader, bool alternate)
			{
				var map = m.World.Map;
				var b = map.Bounds;
				var ring = TankSneak.Ring(b.Left, b.Top, b.Right - 1, b.Bottom - 1,
					Math.Max(1, m.Info.TankSneakRingInset), Math.Max(2, m.Info.TankSneakRingStep));
				route.Clear();
				legIndex = 0;
				if (ring.Count >= 4 && (!retreating || (leader.Location - destination).LengthSquared > 100))
				{
					var start = TankSneak.Nearest(ring, leader.Location.X, leader.Location.Y);
					var end = TankSneak.Nearest(ring, destination.X, destination.Y);
					forward = alternate ? !forward : (end - start + ring.Count) % ring.Count <= ring.Count / 2;
					var mobile = leader.TraitOrDefault<Mobile>();
					foreach (var p in TankSneak.Arc(ring, start, end, forward))
					{
						var cell = new CPos(p.X, p.Y);
						if ((alternate && p == ring[start]) || (leader.Location - cell).LengthSquared <= 4 || !map.Contains(cell) ||
							(mobile != null && mobile.Locomotor.MovementCostForCell(cell) == PathGraph.MovementCostForUnreachableCell))
							continue;

						route.Add(cell);
					}
				}

				route.Add(destination);
			}

			void BeginArc(int now, IPressureContext ctx, Actor leader)
			{
				stage = TankSneak.Stage.Travel;
				switched = blocked = false;
				LayArc(leader, false);
				SendLeg(now, ctx, leader);
			}

			void SendLeg(int now, IPressureContext ctx, Actor leader)
			{
				if (!CheckLeg(leader.Location, route[legIndex]))
				{
					Divert(now, ctx, leader);
					return;
				}

				legTick = now;
				Report("travel", "none");
				ctx.Move(Id, ids, route[legIndex], !retreating && legIndex == route.Count - 1);
			}

			void Divert(int now, IPressureContext ctx, Actor leader)
			{
				if (!switched)
				{
					switched = true;
					LayArc(leader, true);
					if (CheckLeg(leader.Location, route[0]))
					{
						legTick = now;
						Report("travel", "other_arc");
						ctx.Move(Id, ids, route[0], !retreating && route.Count == 1);
						return;
					}
				}

				if (!retreating)
					Return(now, ctx, leader, "unsafe");
				else
				{
					// Both exits blocked. Retain ownership and retry after the next memory refresh.
					blocked = true;
					if (blockedAt < 0)
						blockedAt = now;
					ctx.Move(Id, ids, leader.Location, false);
					nextOrderTick = now + TankSneakPickIntervalTicks;
					Report("blocked", "hold");
				}
			}

			void Return(int now, IPressureContext ctx, Actor leader, string reason)
			{
				if (hitRun)
					CloseStrike();

				retreating = true;
				returnReason = reason;
				Report("return", "home");
				destination = m.Player.HomeLocation;
				BeginArc(now, ctx, leader);
				returnDeadline = now + 2L * Math.Max(1, m.Info.TankSneakLegTimeoutTicks) * (route.Count + 2L);
			}

			void FinishReturn(int now, IPressureContext ctx, Actor leader)
			{
				if (lastAnchor)
				{
					if (!noAnchor && (leader.Location - escape).LengthSquared <= 4)
						End(now, ctx, "anchor_arrived");
					else if (now - legTick >= Math.Max(1, m.Info.TankSneakLegTimeoutTicks))
						End(now, ctx, "anchor_timeout");

					return;
				}

				var safe = true;
				foreach (var member in Held())
					if (m.TankSneakExposure(member.Location) > bar)
						safe = false;

				if (safe)
				{
					End(now, ctx, "safe_release");
					return;
				}

				lastAnchor = true;
				legTick = now;
				var found = false;
				if (fallback.HasValue)
				{
					destination = escape = fallback.Value;
					found = CheckLeg(leader.Location, escape);
				}

				if (!found)
					found = QuietAnchor(leader, null, out escape, fallback.HasValue ? 2 : 3);
				destination = escape;
				if (found)
				{
					ctx.Move(Id, ids, escape, false);
					Report("escape", "anchor");
				}
				else
				{
					Report("blocked", "no_anchor");
					noAnchor = true;
				}
			}

			// Check up to three untried anchors by distance, in stable ring order. Prefer the quietest safe one.
			bool QuietAnchor(Actor leader, CPos? avoid, out CPos chosen, int limit = 3)
			{
				triedAnchors ??= new HashSet<CPos>();
				return m.QuietRaidAnchor(leader, avoid, null, bar, triedAnchors, ref legThreat, out chosen, limit);
			}

			void FinishRaid(int now, string reason)
			{
				if (hitRun)
					CloseStrike();

				var wait = Knob("ts.repeat_wait_ticks", 1500, 500, 9000);
				var factor = Knob("ts.repeat_backoff_pct", 200, 100, 400);
				var idle = reason == "no_weak_target" && startValue == 0;
				if (!idle)
					retryWait = TankSneak.NextWait(wait, retryWait, factor,
						aborted || reason == "all_lost" || payoff.OwnValueLost > 0, payoff.EnemyEconDamage > 0);
				nextRaid = now + (idle ? TankSneakPickIntervalTicks : retryWait);
				Report("end", "none", reason);
			}

			void ResetRaid()
			{
				hitRun = false;
				strikes = 0;
				anchor = default;
				route.Clear();
				heldBuf.Clear();
				scores.Clear();
				raidSites.Clear();
				choice = null;
				destination = default;
				travelDeadline = returnDeadline = startValue = 0;
				targetId = 0;
				readyTick = -1;
				legIndex = legTick = huntStart = nextOrderTick = startTick = budget = 0;
				returnReason = null;
				legThreat = 0;
#if CAMEO_DEV_LOGGING
				siteKind = null;
				siteThreat = 0;
#endif
				blockedAt = -1;
				fallback = null;
				triedAnchors?.Clear();
				lastAnchor = noAnchor = false;
				escape = default;
				repeat = retreating = switched = forward = blocked = aborted = outpost = false;
				stage = TankSneak.Stage.Idle;
			}

			[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
			void Report(string phase, string turned, string reason = "")
			{
#if CAMEO_DEV_LOGGING
				var row = m.PressureLine("ts", phase, null, phase != "refused");
				if (row == null)
					return;

				m.CommitPressure(row.Str("play", Id).Int("run", repeat ? run : run + 1)
					.Str("type", choice.Name).Int("speed", parts.Speed).Int("cloak", parts.Cloak)
					.Int("damage", parts.Damage).Int("cost", parts.Cost).Int("score", scores[choice])
					.Int("units", ids.Count).Long("value", PresentValue()).Long("harass", raidValue).Long("budget", budget)
					.Int("minutes", growth.Minutes).Int("wanted", growth.Wanted).Int("after_cap", growth.Capped)
					.Long("cap", cap).Bool("allowed", phase != "refused" && reason != "harass_cap")
					.Str("kind_target", siteKind ?? "").Bool("outpost", outpost).Int("site_threat", siteThreat)
					.Int("x", destination.X).Int("y", destination.Y).Int("leg_threat", legThreat)
					.Int("bar", bar).Str("turned", turned).Str("detail", reason)
					.Int("lost", repeat ? payoff.OwnValueLost : 0).Int("econ", repeat ? payoff.EnemyEconDamage : 0)
					.Int("next_wait", phase == "end" ? retryWait : 0));
#endif
			}
		}
	}
}
