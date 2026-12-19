#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using System.Globalization;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Dev
{
	/// <summary>World-owned formatter for confirmed placement receipts on the active DEV decision stream.</summary>
	public sealed class ModuleScorecardReceiptWriterDev
	{
		const string SwitchArg = "Cameo.ModuleScorecardReceipts";
		const int MaxIssuers = 128;
		const int MaxOpen = 4096;

		sealed class Issuer
		{
			public string Label;
			public int FirstTick;
			public int Sequence;
		}

		readonly record struct Scope(int Seat, uint Producer, string Queue);
		readonly record struct Episode(Scope Scope, uint Id);

		readonly BotDecisionLogSinkDev sink;
		readonly string gameUid;
		readonly string startedUtc;
		readonly Dictionary<Scope, Issuer> issuers = new();
		readonly HashSet<Episode> open = new();
		readonly Dictionary<Player, int> seats = new();
		readonly HashSet<int> seatsWithAdmissions = new();
		bool overflowed;
		bool finished;

		ModuleScorecardReceiptWriterDev(World world, BotDecisionLogSinkDev sink, string gameUid)
		{
			this.sink = sink;
			this.gameUid = gameUid;
			startedUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
			for (var i = 0; i < world.Players.Length; i++)
			{
				var player = world.Players[i];
				if (player.IsBot && !player.NonCombatant && !AblationGate.Off(player, AblationIds.ModuleScorecardReceipts)
					&& !AblationGate.Off(player, AblationIds.BotDecisionLog))
					seats.Add(player, i);
			}
		}

		public static ModuleScorecardReceiptWriterDev TryStart(World world, BotDecisionLogSinkDev sink)
		{
			if (sink == null || !sink.Enabled || !CameoDevArgs.IsEnabled(SwitchArg))
				return null;

			var uid = world.LobbyInfo?.GlobalSettings?.GameUid;
			if (string.IsNullOrEmpty(uid))
				return null;

			var writer = new ModuleScorecardReceiptWriterDev(world, sink, uid);
			if (writer.seats.Count == 0)
				return null;

			sink.SetScorecardStart(writer.startedUtc);
			return writer;
		}

		public void ObservePlacement(Player player, in BotQueueTransition transition)
		{
			if (finished || !sink.ScorecardHeaderWritten || transition.EpisodeId == 0 || transition.ProducerActorId == 0
				|| !seats.TryGetValue(player, out var seat)
				|| transition.Kind is not (BotQueueTransitionKind.PlacementOrdered or BotQueueTransitionKind.Placed or BotQueueTransitionKind.Removed))
				return;

			var scope = new Scope(seat, transition.ProducerActorId, transition.Queue);
			var episode = new Episode(scope, transition.EpisodeId);
			if (transition.Kind == BotQueueTransitionKind.PlacementOrdered)
			{
				// The queue owner has already run its applicable placement policy and chosen the exact site.
				// This receipt covers an admitted intent. READY by itself does not establish an opportunity.
				if (!transition.PlayerActive || transition.ProducerLive != true || transition.Site == null || open.Contains(episode))
					return;

				if (open.Count >= MaxOpen || (issuers.Count >= MaxIssuers && !issuers.ContainsKey(scope)))
				{
					overflowed = true;
					return;
				}

				if (!issuers.TryGetValue(scope, out var issuer))
				{
					issuer = new Issuer
					{
						Label = scope.Producer.ToString(CultureInfo.InvariantCulture) + ":" + scope.Queue,
						FirstTick = transition.Tick
					};
					issuers.Add(scope, issuer);
				}

				// The owner issues monotonically increasing IDs for live item instances. Retries reuse their original intent and deadline.
				open.Add(episode);
				seatsWithAdmissions.Add(seat);
				sink.Commit(Line(scope, issuer, transition.Tick, "admit").Long("episode", episode.Id).Int("generation", 0)
					.Int("window_end", transition.Tick + BotQueuePendingTerminal.MaxInFlightTicks)
					.Bool("enabled", true).Bool("issuer_owned", true).Bool("ready", true).Bool("legal", true).Bool("safe", true));
				return;
			}

			if (!open.Remove(episode))
				return;

			var placed = transition.Kind == BotQueueTransitionKind.Placed && transition.PlacedActorId != 0;
			sink.Commit(Line(scope, issuers[scope], transition.Tick, "terminal").Long("episode", episode.Id).Int("generation", 0)
				.Str("outcome", placed ? "placed" : "unknown").Bool("confirmed_own", placed)
				.Str("observation_source", placed ? "own_world_placement" : null));
		}

		public bool Finish(int tick)
		{
			if (finished)
				return false;

			finished = true;
			foreach (var (scope, issuer) in issuers)
				sink.Commit(Line(scope, issuer, tick, "seal").Int("covered_from", issuer.FirstTick).Bool("complete", !overflowed));

			if (sink.ScorecardHeaderWritten && !overflowed)
				foreach (var seat in seats.Values)
					if (!seatsWithAdmissions.Contains(seat))
						sink.Commit(Line(new Scope(seat, 0, string.Empty), new Issuer { Label = "@seat" }, tick, "no_admissions"));

			seatsWithAdmissions.Clear();
			open.Clear();
			issuers.Clear();
			seats.Clear();
			return true;
		}

		BotDecisionLine Line(Scope scope, Issuer issuer, int tick, string phase) =>
			BotDecisionLine.Begin("scorecard_receipt", tick, "base_builder")
				.Int("receipt_v", 1).Str("game_uid", gameUid).Str("started_utc", startedUtc).Int("seat", scope.Seat)
				.Str("channel", "placement").Str("issuer", issuer.Label).Int("receipt_seq", ++issuer.Sequence).Str("phase", phase);
	}
}
#endif
