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
using System.IO;
using System.Text;
using System.Collections.Generic;
using OpenRA.Graphics;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[TraitLocation(SystemActors.World)]
	[Desc("Development-only economy health capture.")]
	public sealed class AiEconomyHealthCaptureDevInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) => new AiEconomyHealthCaptureDev();
	}

	public sealed class AiEconomyHealthCaptureDev : IWorldLoaded, ITick, IGameOver, INotifyActorDisposing
	{
		const int MaximumPlayers = 64;
		readonly List<AiEconomyHealthRecorderDev> recorders = [];
		// PERF-SPK-01: batches are handed to the shared queue every FlushEveryTicks ticks (enqueue-only, never blocks).
		const int FlushEveryTicks = 150;
		AiQueuedJsonlWriter health;
		AiQueuedJsonlWriter raw;
		int tickCount;
		bool ended;
#if CAMEO_DEV_LOGGING
			// One entry per bot seat holding ALL its BaseBuilderBotModuleCA instances (one per bot type). Only the enabled one is drained and summarised.
			readonly List<List<OpenRA.Mods.CA.Traits.BaseBuilderBotModuleCA>> powerCensus = [];

		static OpenRA.Mods.CA.Traits.BaseBuilderBotModuleCA ActiveCensus(List<OpenRA.Mods.CA.Traits.BaseBuilderBotModuleCA> seat)
		{
			foreach (var module in seat)
				if (!module.IsTraitDisabled)
					return module;
			return null;
		}
#endif

		void IWorldLoaded.WorldLoaded(World world, WorldRenderer renderer)
		{
			if (!world.WorldActor.Trait<OpenRA.Mods.CA.Traits.CameoLogHub>().Sink.Enabled)
				return;

			if (!AiMatchLogWriter.Eligible(world.Type, world.IsReplay, world.IsLoadingGameSave, Game.IsHost))
				return;
			var uid = world.LobbyInfo.GlobalSettings.GameUid;
			var directory = Path.Combine(Platform.SupportDir, "Logs", "economy", uid.ToString());
			var healthName = Path.Combine("economy", uid.ToString(), "cameo-ai-economy-health.jsonl");
			var rawName = Path.Combine("economy", uid.ToString(), "cameo-ai-economy-raw.jsonl");
			var attemptedPath = directory;
			try
			{
				if (!Guid.TryParse(uid.ToString(), out _))
					throw new IOException("Invalid game UID for economy capture");
				Directory.CreateDirectory(directory);
				attemptedPath = Path.Combine(Platform.SupportDir, "Logs", healthName);
				health = new AiQueuedJsonlWriter(healthName, "economy-health");
				attemptedPath = Path.Combine(Platform.SupportDir, "Logs", rawName);
				raw = new AiQueuedJsonlWriter(rawName, "economy-raw");
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException)
			{
				health = null;
				raw = null;
				Log.Write("debug", "Economy health capture unavailable: " + e.GetType().Name + " path=" + attemptedPath);
				return;
			}

			foreach (var player in world.Players)
			{
				if (!AiMatchLogWriter.IsLoggableBot(player))
					continue;
#if CAMEO_DEV_LOGGING
				// PT1220 crash fix: a bot player carries one BaseBuilderBotModuleCA per bot type, so TraitOrDefault throws.
				// Keep every instance per seat; the enabled one is chosen at drain/summary time, when conditions are settled.
				var seatModules = new List<OpenRA.Mods.CA.Traits.BaseBuilderBotModuleCA>(player.PlayerActor.TraitsImplementing<OpenRA.Mods.CA.Traits.BaseBuilderBotModuleCA>());
				if (seatModules.Count > 0 && powerCensus.Count < MaximumPlayers)
					powerCensus.Add(seatModules);
#endif
				var recorder = player.PlayerActor.TraitOrDefault<AiEconomyHealthRecorderDev>();
				if (recorder == null || recorders.Count == MaximumPlayers)
					continue;
				recorder.Activate(uid, health, raw);
				recorders.Add(recorder);
				recorder.Observe(world.WorldTick);
			}
		}

		void ITick.Tick(Actor self)
		{
			if (ended)
				return;
			foreach (var recorder in recorders)
				recorder.Observe(self.World.WorldTick);
			if (++tickCount % FlushEveryTicks == 0)
			{
#if CAMEO_DEV_LOGGING
				DrainPowerCensus();
#endif
				health?.Flush(self.World.WorldTick);
				raw?.Flush(self.World.WorldTick);
			}
		}

		void IGameOver.GameOver(World world)
		{
			if (ended)
				return;
			ended = true;
#if CAMEO_DEV_LOGGING
			// Census rows and one summary per census bot go into the same batch before the terminal drain.
			DrainPowerCensus();
			foreach (var seat in powerCensus)
				if (ActiveCensus(seat) is { } census)
					health?.TryWrite(census.PowerCensusSummaryRow());
#endif
			// PERF-SPK-01: drain and check before any terminal row, so a worker failure seen here reads as incomplete
			// (the recorders read Complete while they write the end record).
			health?.BeginTerminal(world.WorldTick);
			raw?.BeginTerminal(world.WorldTick);
			foreach (var recorder in recorders)
				recorder.Observe(world.WorldTick, terminal: true);
			health?.EndTerminal(world.WorldTick);
			raw?.EndTerminal(world.WorldTick);
			AiLogWriteQueue.FlushSharedForGameEnd();
		}

#if CAMEO_DEV_LOGGING
		void DrainPowerCensus()
		{
			foreach (var seat in powerCensus)
				ActiveCensus(seat)?.PowerCensusDrain(row => health != null && health.TryWrite(row));
		}
#endif

		void INotifyActorDisposing.Disposing(Actor self)
		{
			// Leaving a world early closes handles without inventing an end-of-match watermark. Hand-off only, never a drain.
			ended = true;
			health?.Close(self.World.WorldTick);
			raw?.Close(self.World.WorldTick);
		}
	}

}
