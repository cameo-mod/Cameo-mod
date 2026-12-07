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
using System.Text;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	/// <summary>
	/// BDL-ALL-01 (USER: "all states from ALL bot modules"): the bot itself is a decision-log source. Every 300 ticks (spread by the sink) it
	/// writes one "state" line per enabled IBotTick module (calls, time, orders queued since the last line, plus the module's own fields when it
	/// implements <see cref="IBotModuleStateLog"/>), one summary line (disabled modules, orders by issuers that are not tick modules) and one
	/// "series" line (cash, army value, own unit counts, losses, the enemy value this player sees now). Observation only: it reads fields and
	/// traits, commits to the buffered sink and changes nothing. With the log off, nothing here runs (one bool test per module call).
	/// </summary>
	public sealed partial class ModularBot : IBotDecisionSource
	{
		bool moduleLogOn;
		int moduleLogSeat = -1;
		long[] moduleLogTicks;
		long[] moduleLogMax;
		int[] moduleLogCalls;
		readonly Dictionary<string, int> ordersByIssuer = new();
		int ordersQueuedTotal;
		PlayerResources moduleLogResources;
		PlayerStatistics moduleLogStats;
		readonly Dictionary<string, int> seriesByType = new();

		// BDL-ALL-02: the window each module line covers starts here (the previous dump, or the activation), and the series deltas
		// are measured from the previous series line.
		int moduleWindowFrom;
		int lastEarned;
		int lastDeathsCost;

		string IBotDecisionSource.ModuleId => "modular_bot";

		/// <summary>Called at the end of Activate: arms the per-module counters only when the log runs for this game.</summary>
		void RegisterModuleLog(OpenRA.Player p)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			moduleLogOn = true;
			moduleLogSeat = Array.IndexOf(world.Players, p);
			moduleLogTicks = new long[tickModules.Length];
			moduleLogMax = new long[tickModules.Length];
			moduleLogCalls = new int[tickModules.Length];
			moduleLogResources = p.PlayerActor.TraitOrDefault<PlayerResources>();
			moduleLogStats = p.PlayerActor.TraitOrDefault<PlayerStatistics>();
			moduleWindowFrom = world.WorldTick;
			decisionHub.RegisterDecisionSource(this);
		}

		void RecordModuleLog(int index, long ticks)
		{
			moduleLogTicks[index] += ticks;
			moduleLogCalls[index]++;
			if (ticks > moduleLogMax[index])
				moduleLogMax[index] = ticks;
		}

		void CountQueuedOrder(string by)
		{
			ordersQueuedTotal++;
			var key = by ?? "none";
			ordersByIssuer.TryGetValue(key, out var n);
			ordersByIssuer[key] = n + 1;
		}

		static long Micros(long ticks) => ticks * 1_000_000 / System.Diagnostics.Stopwatch.Frequency;

		// Activate can precede publication of world.Players. Retry on observation, not on every BotTick.
		void ResolveModuleLogSeat()
		{
			if (moduleLogSeat < 0)
				moduleLogSeat = Array.IndexOf(world.Players, player);
		}

		string ModuleLogLabel(object module) => issuerOf.TryGetValue(module, out var n) ? n : module.GetType().Name;

		void IBotDecisionSource.DescribeSwitches(IBotDecisionSink sink, int tick)
		{
			if (!IsEnabled || tickModules == null)
				return;

			ResolveModuleLogSeat();
			sink.Commit(BotDecisionLine.Begin("switch", tick, "modular_bot")
				.Int("seat", moduleLogSeat).Str("name", "bot_type").Str("value", info.Type));
			foreach (var t in tickModules)
				sink.Commit(BotDecisionLine.Begin("switch", tick, "modular_bot")
					.Int("seat", moduleLogSeat).Str("name", "module:" + ModuleLogLabel(t)).Str("value", t.IsTraitEnabled() ? "on" : "off"));
		}

		void IBotDecisionSource.DescribeState(IBotDecisionSink sink, int tick)
		{
			if (!IsEnabled || !moduleLogOn)
				return;

			ResolveModuleLogSeat();
			var disabled = new StringBuilder();
			for (var i = 0; i < tickModules.Length; i++)
			{
				var t = tickModules[i];
				var label = ModuleLogLabel(t);
				if (!t.IsTraitEnabled())
				{
					if (disabled.Length > 0)
						disabled.Append('|');
					disabled.Append(label);

					// The window ends here too: a disabled module's counters are cleared, so a re-enabled module starts the next window at zero.
					ordersByIssuer.Remove(label, out _);
					moduleLogTicks[i] = 0;
					moduleLogMax[i] = 0;
					moduleLogCalls[i] = 0;
					continue;
				}

				ordersByIssuer.Remove(label, out var moduleOrders);
				var line = BotDecisionLine.Begin("state", tick, "modular_bot")
					.Int("seat", moduleLogSeat)
					.Str("bot_module", label)
					.Str("module_state", moduleLogCalls[i] > 0 ? "running" : "paused")
					.Int("window_from_tick", moduleWindowFrom)
					.Int("calls", moduleLogCalls[i])
					.Long("us_total", Micros(moduleLogTicks[i]))
					.Long("us_max", Micros(moduleLogMax[i]))
					.Int("orders", moduleOrders);

				// The optional per-module hook: a module adds its own fields to its line. A failing hook names itself and the rest still write.
				if (t is IBotModuleStateLog hook)
				{
					try
					{
						hook.DescribeModuleState(line);
					}
					catch (Exception e)
					{
						line.Str("hook_error", e.GetType().Name);
					}
				}

				sink.Commit(line);
				moduleLogTicks[i] = 0;
				moduleLogMax[i] = 0;
				moduleLogCalls[i] = 0;
			}

			// Orders charged to issuers that are not tick modules (attack responses, providers issuing as themselves), sorted by name.
			var otherKeys = new List<string>(ordersByIssuer.Keys);
			otherKeys.Sort(StringComparer.Ordinal);
			var other = new StringBuilder();
			foreach (var k in otherKeys)
			{
				if (other.Length > 0)
					other.Append(';');
				other.Append(k).Append('=').Append(ordersByIssuer[k]);
			}

			ordersByIssuer.Clear();
			sink.Commit(BotDecisionLine.Begin("state", tick, "modular_bot")
				.Int("seat", moduleLogSeat)
				.Str("bot_module", "summary")
				.Str("disabled_modules", disabled.ToString())
				.Str("orders_other_issuers", other.ToString())
				.Int("orders_queued", ordersQueuedTotal)
				.Int("orders_pending", orders.Count)
				.Int("orders_dropped_total", DroppedOrders)
				.Bool("gated", IsGated));
			ordersQueuedTotal = 0;
			moduleWindowFrom = tick;

			sink.Commit(SeriesLine(tick));
		}

		/// <summary>
		/// The economy and army series for this seat. One pass over the valued actors: own units (by type) and buildings with their value,
		/// and the enemy units and buildings this player can see now (what the bot could know, never hidden state). The pass's own time goes
		/// into the line ("us"), so the cost is in the log.
		/// </summary>
		BotDecisionLine SeriesLine(int tick)
		{
			var started = System.Diagnostics.Stopwatch.GetTimestamp();
			int ownUnits = 0, ownBuildings = 0, seenUnits = 0, seenBuildings = 0, harvesters = 0;
			long ownUnitValue = 0, ownBuildingValue = 0, seenUnitValue = 0, seenBuildingValue = 0, harvesterValue = 0;
			seriesByType.Clear();
			var scanned = 0;
			foreach (var a in world.ActorsHavingTrait<Valued>())
			{
				scanned++;
				if (a.IsDead || a.Owner == null)
					continue;

				var cost = a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
				var building = a.Info.HasTraitInfo<BuildingInfo>();
				if (a.Owner == player)
				{
					if (building)
					{
						ownBuildings++;
						ownBuildingValue += cost;
					}
					else
					{
						ownUnits++;
						ownUnitValue += cost;
						if (a.Info.HasTraitInfo<HarvesterInfo>())
						{
							harvesters++;
							harvesterValue += cost;
						}

						seriesByType.TryGetValue(a.Info.Name, out var n);
						seriesByType[a.Info.Name] = n + 1;
					}
				}
				else if (a.IsInWorld && player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy && a.CanBeViewedByPlayer(player))
				{
					if (building)
					{
						seenBuildings++;
						seenBuildingValue += cost;
					}
					else
					{
						seenUnits++;
						seenUnitValue += cost;
					}
				}
			}

			var types = new List<string>(seriesByType.Keys);
			types.Sort(StringComparer.Ordinal);
			var byType = new StringBuilder();
			foreach (var k in types)
			{
				if (byType.Length > 0)
					byType.Append(';');
				byType.Append(k).Append('=').Append(seriesByType[k]);
			}

			// Income and spending since the previous series line, from the player's own running totals.
			var line = BotDecisionLine.Begin("series", tick, "modular_bot")
				.Int("seat", moduleLogSeat);

			// A missing provider writes no resource fields (absent, not 0), and the income baseline stays where it was.
			if (moduleLogResources != null)
			{
				var earned = moduleLogResources.Earned;
				line.Int("income_since_last", earned - lastEarned)
					.Int("cash", moduleLogResources.Cash)
					.Int("resources", moduleLogResources.Resources)
					.Int("resource_capacity", moduleLogResources.ResourceCapacity);
				lastEarned = earned;
			}

			line.Int("own_units", ownUnits)
				.Long("own_unit_value", ownUnitValue)
				.Int("own_buildings", ownBuildings)
				.Long("own_building_value", ownBuildingValue)
				.Str("own_units_by_type", byType.ToString())
				.Int("harvesters", harvesters)
				.Long("harvester_value", harvesterValue)
				.Int("enemy_seen_units", seenUnits)
				.Long("enemy_seen_unit_value", seenUnitValue)
				.Int("enemy_seen_buildings", seenBuildings)
				.Long("enemy_seen_building_value", seenBuildingValue);

			if (moduleLogStats != null)
			{
				line.Int("value_lost_since_last", moduleLogStats.DeathsCost - lastDeathsCost);
				lastDeathsCost = moduleLogStats.DeathsCost;
			}

			if (moduleLogStats != null)
				line.Int("army_value", moduleLogStats.ArmyValue)
					.Int("assets_value", moduleLogStats.AssetsValue)
					.Int("income", moduleLogStats.Income)
					.Int("kills_cost", moduleLogStats.KillsCost)
					.Int("deaths_cost", moduleLogStats.DeathsCost)
					.Int("units_killed", moduleLogStats.UnitsKilled)
					.Int("units_lost", moduleLogStats.UnitsDead)
					.Int("buildings_killed", moduleLogStats.BuildingsKilled)
					.Int("buildings_lost", moduleLogStats.BuildingsDead);

			// The cost of this line (the scan, the type list and the fields): a game verdict fails any series row with us >= 5000 after tick 10.
			return line.Int("scanned_actors", scanned).Long("us", Micros(System.Diagnostics.Stopwatch.GetTimestamp() - started));
		}
	}
}
