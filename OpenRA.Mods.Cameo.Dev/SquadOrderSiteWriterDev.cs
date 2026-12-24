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
using System.Globalization;
using System.IO;
using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Graphics;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	// M2-e S1b (DEV only; M2E_STRICT_ARMING_AUDIT_DESIGN_02 section 3 A): one sq_order_site row per squad order site that issued at least one order in the game, written at
	// game over to Logs/cameo-ai-squadorder-<game uid>.jsonl. Observation only: it reads the door's DEV tallies, never the game state. The site class and the
	// sq_order_sites_unreached row are joined offline from the tools/audit site tables (the runtime holds no site table). The lease-logic counters are not written
	// yet: no row carries a zero for a counter nobody measures.
	[TraitLocation(SystemActors.World)]
	[Desc("Development-only squad order site row writer (M2-e S1b). Observation only: it writes the squad order door's per-site tallies, never reads the game state.")]
	public sealed class SquadOrderSiteWriterDevInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) => new SquadOrderSiteWriterDev();
	}

	public sealed class SquadOrderSiteWriterDev : IWorldLoaded, IGameOver, INotifyActorDisposing
	{
		AiQueuedJsonlWriter writer;
		string gameUid;

		void IWorldLoaded.WorldLoaded(World world, WorldRenderer renderer)
		{
			// Tallies left by an earlier game in this process must not count toward this one, and must not keep its Player references alive.
			SquadOrderDoor.DevTakeAndReset();

			if (!world.WorldActor.Trait<OpenRA.Mods.CA.Traits.CameoLogHub>().Sink.Enabled)
				return;

			if (!AiMatchLogWriter.Eligible(world.Type, world.IsReplay, world.IsLoadingGameSave, Game.IsHost))
				return;

			// The game uid is both the file name and the game_id of every row: only the id charset of the fitter (letters, digits, _ . -) is accepted.
			var uid = world.LobbyInfo.GlobalSettings.GameUid;
			if (string.IsNullOrEmpty(uid) || uid.Length > 128)
				return;

			foreach (var c in uid)
				if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '.' or '-'))
					return;

			try
			{
				writer = new AiQueuedJsonlWriter($"cameo-ai-squadorder-{uid}.jsonl", "squadorder");
				gameUid = uid;
			}
			catch (Exception e)
			{
				writer = null;
				Log.Write("debug", "Squad order site rows unavailable: " + e.GetType().Name);
			}
		}

		void IGameOver.GameOver(World world)
		{
			if (writer == null)
				return;

			WriteSiteRows(world);
			writer.Close(world.WorldTick);
			writer = null;
			AiLogWriteQueue.FlushSharedForGameEnd(); // bounded drain, as the sibling DEV writers do
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			writer?.Close(self.World.WorldTick); // hand-off only: a game that ends by disposal writes no site rows
			writer = null;
			SquadOrderDoor.DevTakeAndReset(); // drop the tallies and their Player references with the game
		}

		void WriteSiteRows(World world)
		{
			var rows = SquadOrderDoor.DevTakeAndReset()
				.Select(e => (Seat: Array.IndexOf(world.Players, e.Key.Seat), e.Key.File, e.Key.Line, e.Value))
				.Where(r => r.Seat >= 0)
				.OrderBy(r => r.Seat)
				.ThenBy(r => r.File, StringComparer.Ordinal)
				.ThenBy(r => r.Line);

			foreach (var r in rows)
				writer.TryWrite(SiteRow(r.Seat, r.File, r.Line, r.Value));
		}

		// Every value is a number or a compile-time file name plus a line; the uid charset was checked at load. No escaping is needed.
		string SiteRow(int seatIndex, string file, int line, SquadOrderDoor.DevSiteTally tally)
		{
			return "{\"kind\":\"sq_order_site\",\"game_id\":\"" + gameUid
				+ "\",\"seat\":\"seat_" + (seatIndex + 1).ToString(CultureInfo.InvariantCulture)
				+ "\",\"site\":\"" + Path.GetFileName(file) + ":" + line.ToString(CultureInfo.InvariantCulture)
				+ "\",\"issued\":" + tally.Issued.ToString(CultureInfo.InvariantCulture)
				+ ",\"first_tick\":" + tally.FirstTick.ToString(CultureInfo.InvariantCulture)
				+ ",\"last_tick\":" + tally.LastTick.ToString(CultureInfo.InvariantCulture) + "}";
		}
	}
}
