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
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// TANK-SNEAK-01 (USER 12-08): one time per game a group of about 2000 credits of tanks, built as soon as a tank is buildable, sent along the outermost, least
	// observed lane (the map-edge ring) to the enemy backline to kill harvesters. An IPressurePlay: the budget is the director's grant of the shared allocation,
	// the units are claimed and moved only through the director's context (one authority, N3), and nothing is read that the seat cannot see (the observed economy,
	// its own shroud and its threat memory; never a hidden actor or a non-allied HomeLocation). Pure rules: Squads/TankSneak.cs.
	public partial class SquadManagerBotModuleCA
	{
		const string TankSneakBudgetKnob = "ts.budget";
		const string TankSneakLaunchDelayKnob = "ts.launch_delay";
		const string TankSneakAbortRatioKnob = "ts.abort_ratio";
		const int TankSneakPickIntervalTicks = 100;

		AblationLatch ablateTankSneak;
		TankSneakPlay tankSneakPlay;
		ActorInfo tankSneakPick;
		int tankSneakPickTick = -TankSneakPickIntervalTicks;

		/// <summary>The play may start (Info switch and the DEV row ts_tank_sneak). A running play always finishes.</summary>
		internal bool TankSneakOn => Info.TankSneak && !ablateTankSneak.Off(Player, AblationIds.TankSneak);

		// Called once from TraitEnabled: registers the play and reads the public starts at load (PERF RULE: no first-use spike after tick 10).
		void TankSneakRegister()
		{
			if (!Info.TankSneak)
				return;

			InfantryRushStarts();
			PressureRegister(tankSneakPlay ??= new TankSneakPlay(this));
		}

		static int TankSneakCost(ActorInfo ai) => ai.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;

		static bool IsSneakTankInfo(ActorInfo i) =>
			i.HasTraitInfo<MobileInfo>() && i.HasTraitInfo<AttackBaseInfo>() && !i.HasTraitInfo<AircraftInfo>() && !i.HasTraitInfo<HarvesterInfo>()
			&& !i.HasTraitInfo<BuildingInfo>() && !IsRushInfantryInfo(i) && i.TraitInfoOrDefault<MobileInfo>()?.Locomotor != "naval";

		/// <summary>The cheapest buildable armed vehicle at or above the tank price, looked up at most once per TankSneakPickIntervalTicks. Null = no tank is buildable yet.</summary>
		ActorInfo TankSneakPickTank()
		{
			var now = World.WorldTick;
			if (now - tankSneakPickTick < TankSneakPickIntervalTicks)
				return tankSneakPick;

			tankSneakPickTick = now;
			tankSneakPick = Player.PlayerActor.TraitsImplementing<ProductionQueue>()
				.SelectMany(q => q.BuildableItems())
				.Where(ai => IsSneakTankInfo(ai) && !Info.SupportUnitTypes.Contains(ai.Name) && !Info.ExcludeFromSquadsTypes.Contains(ai.Name) && TankSneakCost(ai) >= Info.TankSneakMinTankCost)
				.OrderBy(TankSneakCost)
				.ThenBy(ai => ai.Name)
				.FirstOrDefault();
			return tankSneakPick;
		}

		/// <summary>What the seat sees or remembers of the enemy at a cell (the merged threat grid); 0 with no provider.</summary>
		int TankSneakExposure(CPos cell) => threatProviders == null ? 0 : Math.Max(0, threatProviders.MergedThreatAt(cell));

		sealed class TankSneakPlay : IPressurePlay
		{
			readonly SquadManagerBotModuleCA m;
			readonly PressurePayoff payoff = new();
			readonly List<uint> ids = new();
			readonly Dictionary<uint, (CPos Cell, bool Harvester)> lastVisible = new();
			TankSneak.Stage stage = TankSneak.Stage.Idle;
			List<CPos> route = new();
			CPos destination;
			int budget;
			int startTick;
			int readyTick = -1;
			int legIndex;
			int legTick;
			int huntStart;
			int hops;
			int nextOrderTick;
			uint targetId;
			long startValue;
			bool retreating;

			public TankSneakPlay(SquadManagerBotModuleCA manager)
			{
				m = manager;
			}

			public string Id => "tank_sneak";

			// A running play is always ticked to its end, so a switch turned off mid-game never strands claimed units.
			public bool Enabled => m.TankSneakOn || (stage != TankSneak.Stage.Idle && stage != TankSneak.Stage.Done);

			public PressurePhase Phase => stage switch
			{
				TankSneak.Stage.Idle => PressurePhase.Idle,
				TankSneak.Stage.Forming => PressurePhase.Forming,
				TankSneak.Stage.Done => PressurePhase.Done,
				_ => PressurePhase.Underway,
			};

			public PressurePayoff Payoff => payoff;

			int Knob(string key, int prior, int min, int max) => RefineryLearn.Resolve(m.pressureKnobs, key, prior, min, max);

			public int BudgetWanted(in PressureView view)
			{
				if (stage != TankSneak.Stage.Idle || !m.TankSneakOn || m.TankSneakPickTank() == null)
					return 0;

				return Knob(TankSneakBudgetKnob, m.Info.TankSneakBudget, 1200, 4000);
			}

			public bool TryStart(in PressureView view, int budgetGranted, IPressureContext context)
			{
				if (stage != TankSneak.Stage.Idle || budgetGranted <= 0 || m.TankSneakPickTank() == null)
					return false;

				budget = budgetGranted;
				startTick = view.Tick;
				payoff.StartTick = view.Tick;
				stage = TankSneak.Stage.Forming;
				return true;
			}

			public void Tick(in PressureView view, IPressureContext context)
			{
				var now = view.Tick;
				switch (stage)
				{
					case TankSneak.Stage.Forming:
						Form(now, context);
						break;
					case TankSneak.Stage.Travel:
						Travel(now, context);
						break;
					case TankSneak.Stage.Hunt:
						Hunt(now, context);
						break;
				}
			}

			IEnumerable<Actor> Held()
			{
				if (!m.pressureSquads.TryGetValue(Id, out var squad))
					yield break;

				foreach (var u in squad.Units)
					if (u.Actor != null && !u.Actor.IsDead && u.Actor.IsInWorld)
						yield return u.Actor;
			}

			long PresentValue()
			{
				long sum = 0;
				foreach (var a in Held())
					sum += m.UnitValue(a);

				return sum;
			}

			Actor Leader() => Held().OrderBy(a => a.ActorID).FirstOrDefault();

			void PruneIds(IPressureContext ctx)
			{
				var alive = ctx.Alive(Id, ids);
				ids.Clear();
				ids.AddRange(alive);
			}

			void Form(int now, IPressureContext ctx)
			{
				var tank = m.TankSneakPickTank();
				var cost = tank == null ? 0 : TankSneakCost(tank);
				var claimed = ctx.Claim(Id, PressureUnitCategory.Tank, 8, 0);
				foreach (var id in claimed)
					if (!ids.Contains(id))
						ids.Add(id);

				PruneIds(ctx);
				var present = PresentValue();

				// The unit builder builds the missing tanks (requested units count against the ask, PRESSURE-01).
				var requester = m.unitRequesters?.FirstOrDefault();
				if (tank != null && requester != null && m.pressureBot != null)
				{
					var asked = requester.RequestedProductionCount(m.pressureBot, tank.Name)
						+ m.Player.PlayerActor.TraitsImplementing<ProductionQueue>().Sum(q => q.AllQueued().Count(i => i.Item == tank.Name));
					var demand = TankSneak.Demand(present, budget, cost, asked);
					for (var i = 0; i < demand; i++)
						requester.RequestUnitProduction(m.pressureBot, tank.Name);
				}

				// Complete: the budget is reached, or one more tank would not fit the grant.
				var complete = ids.Count > 0 && (TankSneak.BudgetReached(present, budget) || (cost > 0 && present + cost > budget));
				if (complete && readyTick < 0)
					readyTick = now;

				if (readyTick >= 0 && TankSneak.LaunchDue(now, readyTick, Knob(TankSneakLaunchDelayKnob, m.Info.TankSneakLaunchDelayTicks, 0, 900)))
				{
					Launch(now, ctx);
					return;
				}

				if (now - startTick > m.Info.TankSneakFormTimeoutTicks)
					End(now, ctx, "form_timeout", PressureOutcome.Expired);
			}

			void Launch(int now, IPressureContext ctx)
			{
				var leader = Leader();
				if (leader == null || !PickDestination(leader, ctx, out destination))
				{
					End(now, ctx, leader == null ? "no_units" : "no_destination", PressureOutcome.Expired);
					return;
				}

				startValue = PresentValue();
				payoff.CreditsSpent = (int)Math.Min(int.MaxValue, startValue);
				route = BuildRoute(leader, destination);
				legIndex = 0;
				legTick = now;
				stage = TankSneak.Stage.Travel;
				ctx.Move(Id, ids, route.Count > 0 ? route[0] : destination, route.Count == 0);
			}

			bool PickDestination(Actor leader, IPressureContext ctx, out CPos dest)
			{
				dest = default;
				var sites = ctx.ObservedEconomy();
				if (sites.Count > 0)
				{
					var list = new List<(uint Id, int X, int Y, bool Harvester)>();
					foreach (var s in sites)
						list.Add((s.ActorId, s.Location.X, s.Location.Y, s.Kind == PressureSiteKind.EnemyHarvester));

					var i = TankSneak.PickTarget(list, leader.Location.X, leader.Location.Y);
					if (i >= 0)
					{
						dest = new CPos(list[i].X, list[i].Y);
						return true;
					}
				}

				return NextStart(leader.Location, out dest);
			}

			// The nearest public start position the seat has not explored (its own shroud), else the nearest one at all; none left = false.
			bool NextStart(CPos from, out CPos dest)
			{
				dest = default;
				var best = long.MaxValue;
				var found = false;
				foreach (var pass in new[] { true, false })
				{
					foreach (var s in m.InfantryRushStarts())
					{
						if (pass && m.Player.Shroud.IsExplored(s))
							continue;

						var d = (long)(s.X - from.X) * (s.X - from.X) + (long)(s.Y - from.Y) * (s.Y - from.Y);
						if (d < best && (!hopped.Contains(s)))
						{
							best = d;
							dest = s;
							found = true;
						}
					}

					if (found)
						return true;
				}

				return false;
			}

			readonly HashSet<CPos> hopped = new();

			List<CPos> BuildRoute(Actor leader, CPos dest)
			{
				var map = m.World.Map;
				var b = map.Bounds;
				var ring = TankSneak.Ring(b.Left, b.Top, b.Right - 1, b.Bottom - 1, Math.Max(1, m.Info.TankSneakRingInset), Math.Max(2, m.Info.TankSneakRingStep));
				var result = new List<CPos>();
				if (ring.Count < 4)
					return result;

				var from = TankSneak.Nearest(ring, leader.Location.X, leader.Location.Y);
				var to = TankSneak.Nearest(ring, dest.X, dest.Y);
				var arc = TankSneak.ChooseArc(ring, from, to, p => m.TankSneakExposure(new CPos(p.X, p.Y)));
				var mobile = leader.TraitOrDefault<Mobile>();
				foreach (var p in arc)
				{
					var c = new CPos(p.X, p.Y);
					if (!map.Contains(c) || (mobile != null && mobile.Locomotor.MovementCostForCell(c) == PathGraph.MovementCostForUnreachableCell))
						continue;

					result.Add(c);
				}

				return result;
			}

			bool AbortNow(Actor leader)
			{
				var seen = m.TankSneakExposure(leader.Location);
				var ratio = Knob(TankSneakAbortRatioKnob, m.Info.TankSneakAbortRatioPct, 10, 80);
				return TankSneak.AbortDue(PresentValue(), startValue, ratio, seen, Math.Clamp(m.Info.TankSneakEnemySeenPct, 100, 600));
			}

			// Common head of Travel and Hunt: prune the dead, end when none is left, turn back when the abort rule fires. True = the stage is handled this pass.
			bool Guard(int now, IPressureContext ctx)
			{
				PruneIds(ctx);
				var leader = Leader();
				if (leader == null)
				{
					End(now, ctx, "all_lost", PressureOutcome.Failed);
					return true;
				}

				if (retreating)
				{
					var d = leader.Location - m.Player.HomeLocation;
					if (d.LengthSquared <= 100 || now - legTick > 900)
						End(now, ctx, "retreated", PressureOutcome.Retreated);

					return true;
				}

				if (AbortNow(leader))
				{
					retreating = true;
					legTick = now;
					ctx.Move(Id, ids, m.Player.HomeLocation, false);
					return true;
				}

				return false;
			}

			void Travel(int now, IPressureContext ctx)
			{
				if (Guard(now, ctx))
					return;

				var leader = Leader();
				var target = legIndex < route.Count ? route[legIndex] : destination;
				var arrive = Math.Max(2, m.Info.TankSneakArriveCells);
				if ((leader.Location - target).LengthSquared > arrive * arrive && now - legTick <= m.Info.TankSneakLegTimeoutTicks)
					return;

				legIndex++;
				legTick = now;
				if (legIndex > route.Count)
				{
					stage = TankSneak.Stage.Hunt;
					huntStart = now;
					return;
				}

				ctx.Move(Id, ids, legIndex < route.Count ? route[legIndex] : destination, legIndex >= route.Count);
			}

			void Hunt(int now, IPressureContext ctx)
			{
				if (Guard(now, ctx))
					return;

				if (now - huntStart > m.Info.TankSneakHuntTicks)
				{
					End(now, ctx, "hunt_expired", payoff.EnemyEconDamage > 0 ? PressureOutcome.Success : PressureOutcome.Unknown);
					return;
				}

				var leader = Leader();
				var sites = ctx.ObservedEconomy();
				var current = new HashSet<uint>();
				foreach (var s in sites)
					current.Add(s.ActorId);

				// A harvester or refinery SEEN last pass that the observed economy no longer lists, with a tank near where it stood: a seen kill, counted once (N4).
				foreach (var kv in lastVisible.ToList())
				{
					if (current.Contains(kv.Key) || (kv.Value.Cell - leader.Location).LengthSquared > 100)
						continue;

					m.pressureDamage.Credit(kv.Key, Id, kv.Value.Harvester ? m.Info.TankSneakHarvesterValue : m.Info.TankSneakRefineryValue, payoff);
					lastVisible.Remove(kv.Key);
				}

				var visible = new List<(uint Id, int X, int Y, bool Harvester)>();
				var remembered = new List<(uint Id, int X, int Y, bool Harvester)>();
				lastVisible.Clear();
				foreach (var s in sites)
				{
					var harvester = s.Kind == PressureSiteKind.EnemyHarvester;
					if (ctx.TryResolve(s.ActorId, out var cell, out var visibleNow) && visibleNow)
					{
						visible.Add((s.ActorId, cell.X, cell.Y, harvester));
						lastVisible[s.ActorId] = (cell, harvester);
					}
					else
						remembered.Add((s.ActorId, s.Location.X, s.Location.Y, harvester));
				}

				var pool = visible.Count > 0 ? visible : remembered;
				var pick = TankSneak.PickTarget(pool, leader.Location.X, leader.Location.Y);
				if (pick >= 0)
				{
					if (pool[pick].Id != targetId || now >= nextOrderTick)
					{
						targetId = pool[pick].Id;
						nextOrderTick = now + 75;
						ctx.Move(Id, ids, new CPos(pool[pick].X, pool[pick].Y), true);
					}

					return;
				}

				// Nothing seen or remembered here: scout on to the next public start (at most three hops), then the hunt ends by its own clock.
				if (hops < 3 && now >= nextOrderTick)
				{
					hopped.Add(destination);
					hops++;
					nextOrderTick = now + 75;
					if (NextStart(leader.Location, out var next))
					{
						destination = next;
						ctx.Move(Id, ids, destination, true);
					}
				}
			}

			void End(int now, IPressureContext ctx, string reason, PressureOutcome outcome)
			{
				payoff.EndTick = now;
				payoff.EndReason = reason;
				payoff.Outcome = outcome;
				if (startValue > 0)
					payoff.OwnValueLost = (int)Math.Min(int.MaxValue, Math.Max(0, startValue - PresentValue()));

				if (ids.Count > 0)
					ctx.Release(Id, ids);

				ids.Clear();
				stage = TankSneak.Stage.Done;
			}
		}
	}
}
