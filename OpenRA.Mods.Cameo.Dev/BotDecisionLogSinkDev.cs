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
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Dev
{
	/// <summary>
	/// BOT-DECISION-LOG-01 WP1 development sink. One JSONL file per game under the Logs folder, created
	/// exclusively (never truncated), written through the existing async AiLogFileAppender queue.
	/// Starts only on the host, in a live regular game, when the DEV host switch Cameo.BotDecisionLog=True is passed.
	/// Records: header (once), seat (per player), switch (per configuration switch), state (every 300 ticks).
	/// </summary>
	public sealed class BotDecisionLogSinkDev : IBotDecisionSink
	{
		public const string SwitchArg = "Cameo.BotDecisionLog";
		const string ModArg = "Cameo.ModSha";
		const string EngineArg = "Cameo.EngineSha";
		const string ReplayArg = "Cameo.ReplayName";

		readonly AiLogFileAppender appender;
		readonly List<IBotDecisionSource> sources = new();
		bool headerWritten;

		BotDecisionLogSinkDev(AiLogFileAppender appender)
		{
			this.appender = appender;
		}

		public bool Enabled => true;

		/// <summary>Return a sink only when the DEV switch is on and this is a live host game; otherwise null (the release path).</summary>
		public static BotDecisionLogSinkDev TryStart(World world)
		{
			if (!CameoDevArgs.IsEnabled(SwitchArg)
				|| world.Type != WorldType.Regular || world.IsReplay || world.IsLoadingGameSave || !Game.IsHost)
				return null;

			var session = Guid.NewGuid().ToString("N");
			var name = "cameo-bot-decision-" + session + ".jsonl";
			var appender = new AiLogFileAppender(name, "bot-decision");
			Directory.CreateDirectory(Path.GetDirectoryName(appender.FilePath));
			using (new FileStream(appender.FilePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { }
			return new BotDecisionLogSinkDev(appender);
		}

		public void Register(IBotDecisionSource source)
		{
			ArgumentNullException.ThrowIfNull(source);
			sources.Add(source);
		}

		public void Commit(BotDecisionLine line)
		{
			appender.TryAppend(line.Build() + "\n", line.Tick, out _);
		}

		/// <summary>Called once per world tick by the installer. Writes the header on the first tick, then state every 300 ticks.</summary>
		public void Tick(World world)
		{
			var tick = world.WorldTick;
			if (!headerWritten)
			{
				headerWritten = true;
				WriteHeader(world, tick);
			}

			if (tick > 0 && tick % BotDecisionLogSchema.StatePeriodTicks == 0)
				foreach (var source in sources)
					source.DescribeState(this, tick);
		}

		void WriteHeader(World world, int tick)
		{
			var uid = world.LobbyInfo?.GlobalSettings.GameUid ?? string.Empty;
			var mod = CameoDevArgs.Value(ModArg);
			var engine = CameoDevArgs.Value(EngineArg);
			var replay = CameoDevArgs.Value(ReplayArg);

			Commit(BotDecisionLine.Begin("header", tick)
				.Str("game_uid", uid)
				.Str("map_title", world.Map.Title)
				.Str("map_uid", world.Map.Uid)
				.Long("seed", world.LobbyInfo.GlobalSettings.RandomSeed)
				.Str("mod_sha", mod)
				.Str("engine_sha", engine)
				.Str("sha_source", mod == null || engine == null ? "missing_arg" : "arg")
				.Str("replay_name", replay)
				.Int("seat_count", world.Players.Length));

			for (var i = 0; i < world.Players.Length; i++)
			{
				var p = world.Players[i];
				Commit(BotDecisionLine.Begin("seat", tick)
					.Int("index", i)
					.Str("name", p.PlayerName)
					.Str("faction", p.Faction?.InternalName)
					.Bool("non_combatant", p.NonCombatant));
			}

			Commit(BotDecisionLine.Begin("switch", tick, "decision_log")
				.Str("name", AblationIds.BotDecisionLog)
				.Str("value", "on"));

			foreach (var source in sources)
				source.DescribeSwitches(this, tick);
		}
	}
}
