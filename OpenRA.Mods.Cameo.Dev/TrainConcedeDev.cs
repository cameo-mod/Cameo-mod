// SPDX-License-Identifier: GPL-3.0-or-later
#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	internal sealed class TrainConcedeDev
	{
		readonly World world;
		readonly OpenRA.Player[] seats;
		readonly HashSet<string> recovery = new(StringComparer.Ordinal);
		readonly HashSet<Actor> assets = new();
		readonly HashSet<OpenRA.Player> viable = new();
		readonly Dictionary<OpenRA.Player, TrainConcedeGate.Request> sent = new();
		readonly PlayerStatistics[] stats;
		readonly long[] army;
		readonly bool[] economy;

		internal bool Recorded(OpenRA.Player p, out TrainConcedeGate.Request request) =>
			TrainConcedeGate.Record(p.WinState == WinState.Lost, sent.TryGetValue(p, out request));
		readonly Dictionary<OpenRA.Player, int> emptySince = new();
		bool stopped;

		internal static TrainConcedeDev Start(World w)
		{
			if (Environment.GetEnvironmentVariable("CAMEO_TRAIN_CAMPAIGN_CONCEDE") != "1")
				return null;

			var seats = w.Players.Where(AiMatchLogWriterDev.IsEligiblePlayer).ToArray();
			var referee = w.LocalPlayer;
			if (!TrainConcedeGate.Allow(Game.Settings.Game.Platform == "Null", Game.IsHost,
				w.Type == WorldType.Regular && !w.IsReplay && !w.IsLoadingGameSave,
				w.LobbyInfo.NonBotClients.Count(), referee != null && referee.InternalName == "Referee"
				&& referee.PlayerReference.NonCombatant && !referee.IsBot,
				seats.Length, seats.Any(p => !p.IsBot)))
				return null;

			var result = new TrainConcedeDev(w, seats);
			if (result.stats.Any(s => s == null))
				return null;

			foreach (var p in seats)
			{
				var info = p.PlayerActor.Info.TraitInfoOrDefault<McvExpansionManagerBotModuleInfo>();
				if (info == null || info.McvTypes.Count == 0 || info.ConstructionYardTypes.Count == 0)
					return null;

				result.recovery.UnionWith(info.McvTypes);
				result.recovery.UnionWith(info.ConstructionMcvTypes);
				result.recovery.UnionWith(info.ConstructionYardTypes);
				result.recovery.UnionWith(info.McvFactoryTypes);
			}

			foreach (var a in w.Actors)
				result.Add(a);
			w.ActorAdded += result.Add;
			w.GameOver += result.Stop;
			return result;
		}

		TrainConcedeDev(World w, OpenRA.Player[] roster)
		{
			world = w;
			seats = roster;
			stats = roster.Select(p => p.PlayerActor.TraitOrDefault<PlayerStatistics>()).ToArray();
			army = new long[roster.Length];
			economy = new bool[roster.Length];
		}

		void Add(Actor a)
		{
			if (a.Owner == null || a.IsDead || !(recovery.Contains(a.Info.Name) || a.Info.HasTraitInfo<BaseBuildingInfo>()
				|| a.Info.HasTraitInfo<ProductionInfo>() || a.Info.HasTraitInfo<RefineryInfo>()))
				return;

			assets.Add(a);
			emptySince.Remove(a.Owner);
		}

		internal void Stop()
		{
			if (stopped)
				return;

			stopped = true;
			world.ActorAdded -= Add;
			world.GameOver -= Stop;
			assets.Clear();
		}

		internal void Tick()
		{
			if (stopped || world.IsGameOver)
				return;

			// A transported MCV is out of world but still alive. Ownership changes re-add the actor.
			assets.RemoveWhere(static a => a.IsDead);
			viable.Clear();
			foreach (var a in assets)
				viable.Add(a.Owner);

			// Referee only. Compare one opposing alliance at a time, never sum unrelated enemies.
			for (var i = 0; i < seats.Length; i++)
			{
				if (!seats[i].IsBot || stats[i].ArmyValue < 0)
				{
					Stop();
					return;
				}

				army[i] = 0;
				economy[i] = false;
				for (var j = 0; j < seats.Length; j++)
					if (seats[j].WinState == WinState.Undefined && (i == j || seats[i].IsAlliedWith(seats[j])))
					{
						army[i] += stats[j].ArmyValue;
						economy[i] |= viable.Contains(seats[j]);
					}
			}

			for (var i = 0; i < seats.Length; i++)
			{
				var p = seats[i];
				long strongest = 0;
				for (var j = 0; j < seats.Length; j++)
					if (economy[j] && seats[j].WinState == WinState.Undefined && p.RelationshipWith(seats[j]) == PlayerRelationship.Enemy)
						strongest = Math.Max(strongest, army[j]);

				if (economy[i] || !TrainConcedeGate.Losing(army[i], strongest))
					emptySince.Remove(p);
				else
					emptySince.TryAdd(p, world.WorldTick);
			}

			foreach (var p in seats)
			{
				if (p.WinState != WinState.Undefined || sent.ContainsKey(p) || !emptySince.TryGetValue(p, out var start))
					continue;

				var allyReady = true;
				var enemyStanding = false;
				foreach (var other in seats)
				{
					if (other.WinState != WinState.Undefined)
						continue;

					if (p.IsAlliedWith(other))
						allyReady &= emptySince.TryGetValue(other, out var since) && TrainConcedeGate.Held(world.WorldTick, since);
					else if (p.RelationshipWith(other) == PlayerRelationship.Enemy && viable.Contains(other))
						enemyStanding = true;
				}

				if (!TrainConcedeGate.Due(world.WorldTick, start, allyReady, enemyStanding))
					continue;

				// Replay records the same surrender order as the UI. Do not edit the result or the training stream.
				sent.Add(p, new TrainConcedeGate.Request(world.WorldTick, start));
				world.IssueOrder(new Order("Surrender", p.PlayerActor, false));
				Log.Write("debug", $"TRAIN-CONCEDE uid={world.LobbyInfo.GlobalSettings.GameUid} seat={Array.IndexOf(world.Players, p)} tick={world.WorldTick} since={start} reason={TrainConcedeGate.Reason}");
			}
		}
	}
}
#endif
