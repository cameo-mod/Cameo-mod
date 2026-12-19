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
using System.IO;
using OpenRA.Mods.CA.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[TraitLocation(SystemActors.World)]
	[Desc("BDL-COMPLETE-01: starts the bot decision log when the host ticked Settings > Advanced > bot decision log (CameoDebug.BotDecisionLog).",
		"Off by default; host only; live regular games only. Files: <support dir>/Logs/cameo-bot-decision-<UTC time>-<id>.jsonl.")]
	public sealed class BotDecisionLogInstallerInfo : TraitInfo, Requires<CameoLogHubInfo>
	{
		public override object Create(ActorInitializer init) => new BotDecisionLogInstaller();
	}

	public sealed class BotDecisionLogInstaller : INotifyCreated, ITick, IGameOver, INotifyActorDisposing
	{
		/// <summary>The DEV launch argument of the DEV sink (cameo-dev mod). When it is passed, that sink owns the log and this one stays off.</summary>
		public const string DevSwitchArg = "Cameo.BotDecisionLog";

		public const string FilePrefix = "cameo-bot-decision-";

		BotDecisionLogSink sink;

		/// <summary>True when this game should log: the setting is on, this is the host of a live regular game, and the DEV sink is not armed.</summary>
		public static bool ShouldStart(bool settingOn, bool devArgOn, WorldType type, bool isReplay, bool isLoadingSave, bool isHost) =>
			settingOn && !devArgOn && type == WorldType.Regular && !isReplay && !isLoadingSave && isHost;

		public static string LogDirectory => Path.Combine(Platform.SupportDir, "Logs");

		// The world actor is created before any player actor (World ctor), so the sink is installed before any bot module registers.
		void INotifyCreated.Created(Actor self)
		{
			var world = self.World;
			BotDecisionLogFileWriter writer = null;
			try
			{
#if CAMEO_DEV_LOGGING
				// The generated manifest owns its writer via CameoDevLogSinkInstaller.
				if (Game.ModData?.Manifest.Id == "cameo-dev")
					return;

				var settingOn = Game.ModData?.GetSettings<CameoDebugSettings>()?.BotDecisionLog ?? false;
				OpenRA.Mods.CA.Traits.CameoTelemetry.Capture(world, () => settingOn);
				if (!ShouldStart(settingOn, false, world.Type, world.IsReplay, world.IsLoadingGameSave, Game.IsHost))
					return;
#else
				// USER rule (11-14): an official release has no training and no dev logging. Release reads no box and installs no sink.
				var settingOn = false;
				if (!ShouldStart(settingOn, CameoDevArgs.IsEnabled(DevSwitchArg), world.Type, world.IsReplay, world.IsLoadingGameSave, Game.IsHost))
					return;
#endif

				var name = FilePrefix + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8] + ".jsonl";
				writer = BotDecisionLogFileWriter.Create(LogDirectory, name);
				var created = new BotDecisionLogSink(writer.TryWrite, writer.Complete);
				self.Trait<CameoLogHub>().InstallDecisions(created);
				sink = created;
				Log.Write("debug", "BOT-DECISION-LOG: writing " + writer.FilePath);
			}
			catch (Exception e)
			{
				// A log that cannot start must never stop the game.
				Log.Write("debug", $"BOT-DECISION-LOG: not started: {e.GetType().Name}: {e.Message}");
				writer?.Complete();
				sink = null;
			}
		}

		void ITick.Tick(Actor self) => sink?.Tick(self.World);

		void IGameOver.GameOver(World world) => sink?.Finish(world.WorldTick, "game_over", t => FinalRecords(world, t));

		void INotifyActorDisposing.Disposing(Actor self) => sink?.Finish(self.World.WorldTick, "disposed", t => FinalRecords(self.World, t));

		// The sink calls this inside Finish (once: Finish is idempotent), before the end record and the close. The seats first; then, in DEV builds only, the final rows
		// of the player-actor traits (IBotDecisionFinalRows), in actor-id order.
		void FinalRecords(World world, int tick)
		{
			sink.WriteSeats(world, tick, "seat_final");
#if CAMEO_DEV_LOGGING
			BotDecisionFinalRows.Write(world, sink, tick);
#endif
		}
	}
}
