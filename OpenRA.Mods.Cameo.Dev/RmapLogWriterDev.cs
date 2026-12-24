#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	// E-RMAP-C readers (DEV only; PLAYTEST_20261209D_ERMAP_BC_DESIGN_04 reader table). One queued jsonl file per game (Logs/cameo-ai-rmap-<game uid>.jsonl) with
	// the rows that give the engine's ResourceMapBotModule members a reader before the first playtest that uses E-RMAP-C:
	//   rmap_seat         once per bot seat: the region grid, the priors in force, the seat's FIRST BOT TICK (first_refresh_tick) and whether it came after tick 10.
	//   rmap_census       one region of one seat: knowledge, coverage, the bot's published enemy counts (live + remembered), the remembered resource cells and
	//                     the DEV-only omniscient enemy count (E5: did a pick land on a field with unseen enemies).
	//   rmap_obs          per 250 ticks and seat: the sums of the engine's observation windows (handler calls, captured regions, handler/capture time, peak queue)
	//                     and the cumulative UnknownRegionPicks.
	//   rmap_slow         one row per window whose handler or capture time reached 2 ms (over_budget = 5 ms or more after tick 10, a PERF-rule failure).
	//   picks_on_unknown  at game end per seat: how often CheckResource chose unknown ground (McvExpansionManagerBotModule.UnknownRegionPicks).
	// The call duration of a module's first bot tick is already measured by ModularBot (PERF-SLOW-ROW-01: a "slow" row, module ResourceMapBotModule, for any call
	// of 2 ms or more); with first_refresh_tick of rmap_seat it answers the C gate's question (first tick > 10 AND the call >= 5 ms is a failure).
	// OBSERVATION ONLY. The writer reads numbers the module publishes and, for the census, the world; it writes rows and nothing else. No bot reads it, no sim
	// state changes, no order, no RNG. Cost: a handful of struct reads per tick and ONE region per tick (one FindActorsInCircle over one scan circle), only
	// after tick 10. An official build has no such trait, no file and no row (the trait is mounted by rules/dev/logging.yaml only).
	[TraitLocation(SystemActors.World)]
	[Desc("Development-only E-RMAP-C row writer (rmap_seat, rmap_census, rmap_obs, rmap_slow, picks_on_unknown). Observation only.")]
	public sealed class RmapLogWriterDevInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) => new RmapLogWriterDev();
	}

	public sealed class RmapLogWriterDev : IWorldLoaded, ITick, IGameOver, INotifyActorDisposing
	{
		public const int FlushTicks = 750;
		public const int ObsIntervalTicks = 250;
		public const int CensusHeartbeatTicks = 6000;
		public const int MaxCensusRows = 60000;
		public const int SlowRowCap = 200;

		sealed class SeatState
		{
			public OpenRA.Player Player;
			public string Key;
			public ResourceMapBotModule Module;
			public McvExpansionManagerBotModule Manager;
			public bool Announced;
			public readonly RmapObsWindow Window = new();
		}

		readonly List<SeatState> seats = new();
		readonly RmapVisitCursor cursor = new();
		int[] regionCounts = [];
		RmapCensusGate gate;
		int gateStride;

		World world;
		AiQueuedJsonlWriter writer;
		string gameId;
		int nextFlushTick;
		int nextObsTick = ObsIntervalTicks;
		int censusRows;
		int censusDropped;
		int earlySlowRows;
		int lateSlowRows;
		int slowDropped;
		bool finished;

		void IWorldLoaded.WorldLoaded(World w, WorldRenderer wr)
		{
			if (!w.WorldActor.Trait<OpenRA.Mods.CA.Traits.CameoLogHub>().Sink.Enabled)
				return;

			if (!AiMatchLogWriter.Eligible(w.Type, w.IsReplay, w.IsLoadingGameSave, Game.IsHost))
				return;

			// The game uid is both the file name and the game_id of every row: only the id charset of the fitter (letters, digits, _ . -) is accepted.
			var uid = w.LobbyInfo.GlobalSettings.GameUid;
			if (string.IsNullOrEmpty(uid) || uid.Length > 128)
				return;

			foreach (var c in uid)
				if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '.' or '-'))
					return;

			try
			{
				writer = new AiQueuedJsonlWriter($"cameo-ai-rmap-{uid}.jsonl", "rmap");
			}
			catch (Exception e)
			{
				writer = null;
				Log.Write("debug", "Rmap rows unavailable: " + e.GetType().Name);
				return;
			}

			world = w;
			gameId = uid;

			// The bot seats whose player actor carries the module (a human, a spectator or the neutral player has none that matters). The seat key is the
			// anonymous within-match key of the other DEV rows, never a player name.
			foreach (var p in w.Players)
			{
				if (!AiMatchLogWriterDev.IsLoggableBot(p))
					continue;

				// The Cameo player actor carries TWO ResourceMapBotModule instances (ai.yaml and ResourceMapBotModule@fransbot), so TraitOrDefault would throw.
				// The enabled first one is the instance the harvester reads too (HarvesterBotModuleCA), so the rows describe the module the bot uses.
				var module = p.PlayerActor.TraitsImplementing<ResourceMapBotModule>().FirstOrDefault(t => t.IsTraitEnabled());
				if (module == null)
					continue;

				seats.Add(new SeatState
				{
					Player = p,
					Key = AiMatchLogWriterDev.SeatKey(w, p),
					Module = module,
					Manager = p.PlayerActor.TraitsImplementing<McvExpansionManagerBotModule>().FirstOrDefault(t => t.IsTraitEnabled()),
				});
			}

			regionCounts = new int[seats.Count];
		}

		void ITick.Tick(Actor self)
		{
			if (writer == null || finished)
				return;

			var tick = world.WorldTick;
			for (var i = 0; i < seats.Count; i++)
			{
				var seat = seats[i];
				if (!seat.Announced)
				{
					if (!seat.Module.IsReady)
						continue;

					Announce(i, seat, tick);
				}

				Look(seat, tick);
			}

			if (tick >= nextObsTick)
			{
				nextObsTick = tick + ObsIntervalTicks;
				foreach (var seat in seats)
					if (seat.Announced)
						WriteObs(seat, tick);
			}

			// PERF rule: no census work in ticks 0..10; after that exactly one region of one seat per tick.
			if (tick > RmapLogRows.EarlyTick)
				CensusVisit(tick);

			if (tick >= nextFlushTick)
			{
				nextFlushTick = tick + FlushTicks;
				writer.Flush(tick);
			}
		}

		void Announce(int index, SeatState seat, int tick)
		{
			var module = seat.Module;
			var regions = module.GetIndicesLength();

			// B runs the one full refresh in the seat's first bot tick, so the smallest LastRefreshTick is that tick.
			var first = int.MaxValue;
			for (var i = 0; i < regions; i++)
			{
				var indice = module.GetIndice(i);
				if (indice != null && indice.LastRefreshTick >= 0 && indice.LastRefreshTick < first)
					first = indice.LastRefreshTick;
			}

			if (first == int.MaxValue)
				first = tick;

			var info = module.Info;
			var shroud = seat.Player.Shroud;
			Write(RmapLogRows.Seat(gameId, seat.Key, tick, regions, module.GetIndiceColumnCount(), module.GetIndiceRowCount(), module.GetIndiceSideLength(),
				module.GetIndiceScanRadius(), first, info.ObservationCapturesPerTick, info.RegionReadyObservedPercent, info.RegionVisibleFreshTicks,
				info.RegionStaleCycles, info.ObservationTiming, shroud.ExploreMapEnabled, shroud.FogEnabled));

			seat.Announced = true;
			regionCounts[index] = regions;
			if (gate == null && regions > 0)
			{
				gateStride = regions;
				gate = new RmapCensusGate(seats.Count * gateStride, CensusHeartbeatTicks);
			}
		}

		// The engine keeps only the LAST window (one bot tick); every world tick takes one look, and RmapObsWindow counts a window once.
		void Look(SeatState seat, int tick)
		{
			var s = seat.Module.LastObservationStats;
			if (!seat.Window.Look(s.HandlerCalls, s.HandlerTimestampTicks, s.CapturedRegions, s.CaptureTimestampTicks, s.PeakQueueDepth,
				s.LostBeforeCapture, s.OldestPendingAgeTicks, s.Coalesced, s.CellsSampled, s.BudgetYields))
				return;

			var handlerUs = RmapLogRows.ToUs(s.HandlerTimestampTicks, Stopwatch.Frequency);
			var captureUs = RmapLogRows.ToUs(s.CaptureTimestampTicks, Stopwatch.Frequency);
			if (!RmapLogRows.IsSlow(handlerUs, captureUs))
				return;

			// The first ticks and the rest have a cap each (as the module rows of ModularBot): a burst of early rows cannot hide a late one.
			var early = tick <= RmapLogRows.EarlyTick;
			if ((early ? earlySlowRows : lateSlowRows) >= SlowRowCap)
			{
				slowDropped++;
				return;
			}

			if (early)
				earlySlowRows++;
			else
				lateSlowRows++;

			Write(RmapLogRows.Slow(gameId, seat.Key, tick, handlerUs, captureUs, s.HandlerCalls, s.CapturedRegions, s.PeakQueueDepth));
		}

		void WriteObs(SeatState seat, int tick)
		{
			var w = seat.Window;
			var frequency = Stopwatch.Frequency;
			Write(RmapLogRows.Obs(gameId, seat.Key, tick, ObsIntervalTicks, w.Windows, w.HandlerCalls, w.Captured,
				RmapLogRows.ToUs(w.HandlerTicks, frequency), RmapLogRows.ToUs(w.CaptureTicks, frequency),
				RmapLogRows.ToUs(w.MaxHandlerTicks, frequency), RmapLogRows.ToUs(w.MaxCaptureTicks, frequency),
				w.PeakQueue, seat.Manager?.UnknownRegionPicks ?? 0,
				w.LostBeforeCapture, w.OldestPendingAgeTicks, w.Coalesced, w.CellsSampled, w.BudgetYields));
			w.Reset();
		}

		void CensusVisit(int tick)
		{
			if (gate == null || !cursor.Next(regionCounts, out var seatIndex, out var region))
				return;

			var seat = seats[seatIndex];
			if (!seat.Announced || region >= gateStride)
				return;

			var indice = seat.Module.GetIndice(region);
			if (indice == null)
				return;

			var knowledge = (int)seat.Module.GetKnowledge(region);
			var omniUnits = 0;
			var omniBases = 0;
			Omniscient(seat, indice, ref omniUnits, ref omniBases);

			var sig = RmapCensusGate.SignatureSeed;
			sig = RmapCensusGate.Mix(sig, knowledge);
			sig = RmapCensusGate.Mix(sig, indice.ObservedCellCount);
			sig = RmapCensusGate.Mix(sig, indice.VisibleCellCount);
			sig = RmapCensusGate.Mix(sig, indice.EnemyUnitCount);
			sig = RmapCensusGate.Mix(sig, indice.EnemyBaseCount);
			sig = RmapCensusGate.Mix(sig, indice.RememberedEnemyUnitCount);
			sig = RmapCensusGate.Mix(sig, indice.RememberedEnemyBaseCount);
			sig = RmapCensusGate.Mix(sig, indice.ResourceCellsCount);
			sig = RmapCensusGate.Mix(sig, indice.RememberedResourceCells);
			sig = RmapCensusGate.Mix(sig, omniUnits);
			sig = RmapCensusGate.Mix(sig, omniBases);
			if (!gate.ShouldEmit(seatIndex * gateStride + region, sig, tick))
				return;

			if (censusRows >= MaxCensusRows)
			{
				censusDropped++;
				return;
			}

			censusRows++;
			Write(RmapLogRows.Census(gameId, seat.Key, tick, region, RmapLogRows.KnowledgeName(knowledge), seat.Module.AgeTicks(region, tick),
				seat.Module.Generation, indice.ScanCellCount, indice.ObservedCellCount, indice.VisibleCellCount, indice.LastVisibleTick, indice.LastRefreshTick,
				indice.EnemyUnitCount, indice.EnemyBaseCount, indice.RememberedEnemyUnitCount, indice.RememberedEnemyBaseCount,
				indice.ResourceCellsCount, indice.RememberedResourceCells, omniUnits, omniBases, indice.TryGetAnchor(out _) ? 1 : 0));
		}

		// DEV ONLY, the truth for E5: the enemies of this seat inside the region's scan circle, seen or not. The bot's census uses the same origin, radius and
		// base-building test, so the two columns are comparable. Nothing here feeds any decision.
		void Omniscient(SeatState seat, ResourceIndice indice, ref int units, ref int bases)
		{
			var origin = world.Map.CenterOfCell(indice.IndiceCenter);
			var radius = WDist.FromCells(seat.Module.GetIndiceScanRadius());
			var baseTypes = seat.Module.Info.EnemyBaseBuildingTypes;
			foreach (var a in world.FindActorsInCircle(origin, radius))
			{
				// The assigned stance: at game over the seat is decided, RelationshipWith answers Ally for every owner and the last rows would count no enemy.
				if (!a.Owner.EnemyPlayersMask.Overlaps(seat.Player.PlayerMask))
					continue;

				if (baseTypes.Contains(a.Info.Name))
					bases++;
				else
					units++;
			}
		}

		/// <summary>Sim thread: admission and a StringBuilder append only.</summary>
		void Write(string row)
		{
			writer?.TryWrite(row);
		}

		void IGameOver.GameOver(World w)
		{
			if (writer == null || finished)
				return;

			finished = true;
			var tick = w.WorldTick;
			foreach (var seat in seats)
			{
				if (!seat.Announced)
					continue;

				WriteObs(seat, tick);
				Write(RmapLogRows.Picks(gameId, seat.Key, tick, seat.Manager?.UnknownRegionPicks ?? 0));
			}

			Write(RmapLogRows.Finish(gameId, tick, seats.Count, censusRows, censusDropped, earlySlowRows + lateSlowRows, slowDropped));
			writer.Close(tick);
			writer = null;
			AiLogWriteQueue.FlushSharedForGameEnd(); // bounded drain, as the sibling DEV writers do
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			writer?.Close(self.World.WorldTick);
			writer = null; // hand-off only, never a drain
		}
	}
}
