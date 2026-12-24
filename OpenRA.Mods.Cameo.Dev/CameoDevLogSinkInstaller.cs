#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using OpenRA.Graphics;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Dev
{
	/// <summary>The development-only endpoint installed behind the resident hub.</summary>
	public sealed class CameoDevLogSink : ICameoLogSink, IFlightRecorderSink
	{
		readonly Actor worldActor;
		readonly Dictionary<int, BotPassiveDiagnosticWriter> passive = new();
		readonly ContextLogWriter context = new();
		public CameoDevLogSink(Actor worldActor) { this.worldActor = worldActor; }
		public bool Enabled => true;
		FlightRecorderPilot flight;
		AiLogStreamReceipt flightReceipt, incidentReceipt;
		AiLogFileAppender terminalAppender;
		string flightGameUid, flightRunId, flightSessionId;
		bool flightEnded;

		// Exclusive reservation at world load only. Never truncate existing evidence.
		static AiLogFileAppender OpenFlightFile(string name, string writer, AiLogStreamReceipt receipt = null)
		{
			var appender = new AiLogFileAppender(name, writer, receipt);
			Directory.CreateDirectory(Path.GetDirectoryName(appender.FilePath));
			using (new FileStream(appender.FilePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { }
			return appender;
		}
		public bool FlightEnabled => flight?.Enabled == true;
		public void FlightExpansion(int playerIndex, int tick, FlightExpansionObservation observation) =>
			flight?.Expansion(playerIndex, tick, observation);
		public void FlightExpansionService(int playerIndex, int tick) => flight?.Service(playerIndex, tick);
		public void FlightRefineryWaitPark(int playerIndex, int tick, int field) => flight?.Park(playerIndex, tick, field);

		internal void StartFlight(World world)
		{
			var profile = CameoDevArgs.Value("Cameo.FlightRecorder");
			if (flight != null || (profile != "Pilot" && profile != "PilotIncidents")
				|| world.Type != WorldType.Regular || world.IsReplay || world.IsLoadingGameSave || !Game.IsHost)
				return;

			var requested = CameoDevArgs.Value("Cameo.FlightRunId");
			var uid = world.LobbyInfo?.GlobalSettings.GameUid;
			if (!Guid.TryParseExact(requested, "N", out var run) || run == Guid.Empty || string.IsNullOrEmpty(uid) || uid.Length > 128)
				return;

			try
			{
				var session = Guid.NewGuid().ToString("N");
				flightGameUid = uid;
				flightRunId = run.ToString("N");
				flightSessionId = session;
				var suffix = flightRunId + "-" + session + ".jsonl";
				flightReceipt = new AiLogStreamReceipt();
				var appender = OpenFlightFile("cameo-flight-" + suffix, "flight-pilot", flightReceipt);
				terminalAppender = OpenFlightFile("cameo-flight-writer-" + suffix, "flight-writer");
				Func<string, int, bool> incidentAppend = null;
				if (profile == "PilotIncidents")
				{
					incidentReceipt = new AiLogStreamReceipt();
					var incidentAppender = OpenFlightFile("cameo-flight-incidents-" + suffix, "flight-incidents", incidentReceipt);
					incidentAppend = (text, tick) => incidentAppender.TryAppend(text, tick, out _) == AiLogAppendResult.Appended;
				}

				flight = new FlightRecorderPilot(uid, run.ToString("N"), session,
					(text, tick) => appender.TryAppend(text, tick, out _) == AiLogAppendResult.Appended, world.WorldTick, incidentAppend);
				if (!flight.Enabled)
					Log.Write("debug", "Flight recorder requested but header admission failed.");
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
			{
				Log.Write("debug", "Flight recorder unavailable: " + e.GetType().Name);
			}
		}

		internal void DrainFlight(int tick)
		{
			if (FlightEnabled)
				flight.Drain(tick);
		}

		internal void EndFlight(int tick, string end)
		{
			if (flight == null || flightEnded)
				return;

			flightEnded = true;
			flight.Complete(tick, end);
			flightReceipt.Seal();
			incidentReceipt?.Seal();

			// Existing bounded game-over drain, once. Never wait on disposal.
			// A later writer may still fail; only these stream snapshots count.
			if (end == "game_over")
				AiLogWriteQueue.Shared.FlushForGameEnd(AiLogWriteQueue.GameEndFlushTimeout, out _);

			var baselineSettled = flightReceipt.TryGetSettled(out var baseline);
			AiLogStreamSnapshot incident = default;
			var incidentSettled = incidentReceipt == null || incidentReceipt.TryGetSettled(out incident);
			var complete = end == "game_over" && baselineSettled && baseline.Clean &&
				incidentSettled && (incidentReceipt == null || incident.Clean);
			var line = JsonSerializer.Serialize(new
			{
				schema = "cameo-flight-writer-v1", game_uid = flightGameUid,
				run_id = flightRunId, session_id = flightSessionId, terminal_tick = tick, end,
				status = complete ? "sink_complete" : "incomplete",
				baseline = baselineSettled ? (AiLogStreamSnapshot?)baseline : null,
				incidents = incidentReceipt != null && incidentSettled ? (AiLogStreamSnapshot?)incident : null,
				incidents_requested = incidentReceipt != null, durable = false,
				diagnostic_only = true, learning_eligible = false
			}) + "\n";
			// This receipt itself is only enqueued: external readback is mandatory.
			if (terminalAppender.TryAppend(line, tick, out _, finalRecord: true) != AiLogAppendResult.Appended)
				Log.Write("debug", "Flight writer terminal receipt refused.");
		}
		public void InsurancePayout(int playerIndex, int tick, string reason, int requested, long before, long after) =>
			worldActor.TraitOrDefault<InsuranceTelemetryDev>()?.Record(playerIndex, tick, reason, requested, before, after);
		public void EngagementLine(string line) => worldActor.TraitOrDefault<AiEngagementLogWriterDev>()?.Append(line);
		public void EngagementEnd(int tick) => worldActor.TraitOrDefault<AiEngagementLogWriterDev>()?.End(tick);
		public void ContextRow(int playerIndex, string fileName, string row, int tick) => context.Enqueue(playerIndex, fileName, row, tick);
		public void FlushContext(int playerIndex, int tick) => context.Flush(playerIndex, tick);
		public void InfantryRejectRow(int playerIndex, string fileName, string row, int tick) =>
			worldActor.TraitOrDefault<InfantryRejectCsvWriterDev>()?.Enqueue(playerIndex, fileName, row, tick);

		// TECH-LOG-01: tech_log.csv rows go through the same DEV writer (flush every 750 ticks and at game end). Header once per seat.
		readonly HashSet<int> techHeaderWritten = new();

		public void TechLogEvent(int playerIndex, string faction, int tick, string kind, string type, string reason)
		{
			var writer = worldActor.TraitOrDefault<InfantryRejectCsvWriterDev>();
			if (writer == null || playerIndex < 0 || playerIndex >= worldActor.World.Players.Length)
				return;

			if (techHeaderWritten.Add(playerIndex))
				writer.Enqueue(playerIndex, TechLogCA.FileName, TechLogCA.Header, tick);

			var seat = AiMatchLogWriterDev.SeatKey(worldActor.World, worldActor.World.Players[playerIndex]);
			writer.Enqueue(playerIndex, TechLogCA.FileName, TechLogCA.Row(tick, seat, faction, kind, type, reason), tick);
		}

		public void MissionRecorded(MissionEvent record)
		{
			Log.Write("debug", record.Event is BotMissionEvent e
				? BotMissionLog.FormatEventLine(record.PlayerInternalName, record.MissionId, e, record.Reason, record.Executor, record.Tick)
				: BotMissionLog.FormatLine(record.PlayerInternalName, record.MissionId, record.Attempt, record.State, record.Reason, record.Executor, record.Tick));
			worldActor.TraitOrDefault<AiMissionLogWriterDev>()?.MissionRecorded(record);
		}

		public void BeginPassive(int playerIndex, bool enabled, string gameUid, string seat, string botType, int tick)
		{
			if (passive.ContainsKey(playerIndex))
				return;
			string path = null;
			try
			{
				var directory = Path.Combine(Platform.SupportDir, "Logs");
				Directory.CreateDirectory(directory);
				path = Path.Combine(directory, $"cameo-ai-botpassive-{gameUid}-{seat}-{tick}.jsonl");
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
			{
				path = null;
			}
			BotPassiveDiagnosticWriter.TryCreate(enabled, path, gameUid, seat, botType, out var writer);
			passive[playerIndex] = writer;
		}

		BotPassiveDiagnosticWriter Writer(int playerIndex) => passive.GetValueOrDefault(playerIndex);
		public void PassiveSquadEvent(int playerIndex, BotPassiveSquadEventSnapshot s) => Writer(playerIndex)?.TryEnqueueSquadEvent(s);
		public void PassiveAttackCommit(int playerIndex, BotPassiveAttackCommitSnapshot s) => Writer(playerIndex)?.TryEnqueueAttackCommit(s);
		public void PassiveAttackAssign(int playerIndex, BotPassiveAttackAssignSnapshot s) => Writer(playerIndex)?.TryEnqueueAttackAssign(s);
		public void PassiveDispatchCheck(int playerIndex, BotPassiveDispatchCheckSnapshot s) => Writer(playerIndex)?.TryEnqueueDispatchCheck(s);
		public void PassiveJobEnd(int playerIndex, BotPassiveJobEndSnapshot s) => Writer(playerIndex)?.TryEnqueueJobEnd(s);
		public void PassiveWaveStart(int playerIndex, BotPassiveWaveStartSnapshot s) => Writer(playerIndex)?.TryEnqueueWaveStart(s);
		public void PassiveWaveSample(int playerIndex, BotPassiveWaveSampleSnapshot s) => Writer(playerIndex)?.TryEnqueueWaveSample(s);
		public void PassiveRallyEnd(int playerIndex, BotPassiveRallyEndSnapshot s) => Writer(playerIndex)?.TryEnqueueRallyEnd(s);
		public void PassiveWaveExit(int playerIndex, BotPassiveWaveExitSnapshot s) => Writer(playerIndex)?.TryEnqueueWaveExit(s);
		public void PassiveHealth(int playerIndex, BotPassiveHealthSnapshot s) => Writer(playerIndex)?.TryEnqueueHealth(s);
		public void PassivePositions(int playerIndex, int tick, IReadOnlyList<BotPassiveUnitPositionSnapshot> roster, int expectedCount, string checksum) =>
			Writer(playerIndex)?.TryEnqueueUnitPosition(tick, roster, expectedCount, checksum);
		public void CompletePassive(int playerIndex, int tick) => Writer(playerIndex)?.Complete(tick);

		// RAID-HARV-01 P3: the raid rows go to the DEV writer trait (admission and a batch append only).
		public void RaidHarvRow(string row, int tick) => worldActor.TraitOrDefault<RaidHarvLogWriterDev>()?.Write(row);
	}

	[TraitLocation(SystemActors.World)]
	[Desc("Installs the development logging sink on the world actor.")]
	public sealed class CameoDevLogSinkInstallerInfo : TraitInfo, Requires<CameoLogHubInfo>
	{
		public readonly bool IssuerJoin = false;

		public override object Create(ActorInitializer init)
		{
			BotDecisionLogSinkDev.Capture(init.Self.World);
			return new CameoDevLogSinkInstaller { JoinEnabled = IssuerJoin };
		}
	}

	public sealed class CameoDevLogSinkInstaller : INotifyCreated, IWorldLoaded, ITick, IGameOver, INotifyActorDisposing
	{
		/// <summary>DEV-ASM-01 (check C2): the one debug.log line that proves this assembly was loaded through the cameo-dev manifest. tools/boot_gate.ps1 -Mod cameo-dev reads it.</summary>
		public const string DevAssemblyLoadedMarker = "[CAMEO-DEV] Dev assembly loaded";

		internal bool JoinEnabled { get; init; }
		CameoDevLogSink sink;
		CameoLogHub hub;
		BotDecisionLogSinkDev decisions;
		internal ModuleScorecardReceiptWriterDev Scorecard { get; private set; }

		void INotifyCreated.Created(Actor self)
		{
			hub = self.Trait<CameoLogHub>();
			if (!CameoTelemetry.Enabled(self.World))
				return;

			sink = new CameoDevLogSink(self);
			hub.Install(sink);
		}

		void IWorldLoaded.WorldLoaded(World world, WorldRenderer renderer)
		{
			Log.Write("debug", DevAssemblyLoadedMarker + " (world " + world.Type + ")");
			if (sink == null)
			{
				hub.ReleaseDecisionSources();
				return;
			}

			sink.StartFlight(world);

			// BOT-DECISION-LOG-01 WP1: host-only, controlled by the saved Advanced checkbox.
			decisions = BotDecisionLogSinkDev.TryStart(world);
			if (decisions != null)
			{
				hub.InstallDecisions(decisions);
				if (JoinEnabled)
				{
					hub.StartJoin(world);
					foreach (var p in world.Players)
					{
						if (p.PlayerActor == null)
							continue;

						foreach (var log in p.PlayerActor.TraitsImplementing<OpenRA.Mods.Cameo.Traits.BotModules.EngagementLogBotModule>())
							log.JoinHub = hub;
						foreach (var garrison in p.PlayerActor.TraitsImplementing<OpenRA.Mods.Cameo.Traits.BotModules.GarrisonContestBotModule>())
							garrison.JoinHub = hub;
					}
				}
				BbSpikePublishPump.Register();
				Scorecard = ModuleScorecardReceiptWriterDev.TryStart(world, decisions);
			}
			else
				hub.ReleaseDecisionSources();
		}

		void ITick.Tick(Actor self)
		{
			sink?.DrainFlight(self.World.WorldTick);
			decisions?.Tick(self.World);
		}
		void IGameOver.GameOver(World world)
		{
			// BOT-DECISION-LOG-01 WP1: the decision end record must be enqueued before the shared game-end flush.
			// E1-c2c: the final rows of the player-actor traits, before the end record. Game over comes once per world, and the sink refuses nothing before Finish.
			if (decisions != null)
				BotDecisionFinalRows.Write(world, decisions, world.WorldTick);

			hub?.EndJoin();
			Scorecard?.Finish(world.WorldTick);
			decisions?.Finish(world.WorldTick);
			sink?.EndFlight(world.WorldTick, "game_over");
		}
		void INotifyActorDisposing.Disposing(Actor self)
		{
			var tick = self.World.WorldTick;
			hub?.EndJoin();
			if (decisions != null)
				BbSpikePublishPump.Unregister();

			if (Scorecard?.Finish(tick) == true)
				decisions?.Finish(tick);

			sink?.EndFlight(tick, "disposed");
		}
	}
}
