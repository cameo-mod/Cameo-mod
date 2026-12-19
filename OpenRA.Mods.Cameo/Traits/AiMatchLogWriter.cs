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
using System.Globalization;
using System.Linq;
using System.Text;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[TraitLocation(SystemActors.World)]
	[Desc("Appends record-only AI match logs for bot players.")]
	public class AiMatchLogWriterInfo : TraitInfo
	{
		[Desc("Name of the append-only AI match log file.")]
		public readonly string FileName = "cameo-ai-matches.jsonl";

		[Desc("World ticks between two stats_timeline samples (earned, spent, army, assets, kills/deaths cost). 0 disables it.")]
		public readonly int SampleIntervalTicks = 750;

		[Desc("Per (observer, enemy) opponent-signature history cap; oldest samples drop once exceeded. 0 keeps the full history for the match record.")]
		public readonly int SignatureHistoryCapPerPair = 0;

		public override object Create(ActorInitializer init) { return new AiMatchLogWriter(this); }
	}

	public class AiMatchLogWriter : IWorldLoaded, IGameOver, ITick, BotModules.IAiSeenProfileSource
	{

		bool written;
		bool eligibleAtWorldLoad;
		// PERF-SEEN-01R: the release fog-honest seen memory has one consumer, the context feature provider
		// (IAiSeenProfileSource); the DEV match record keeps its own memory (AiMatchLogWriterDev). Sample only
		// once a consumer has registered, so a match without one pays nothing.
		bool seenConsumer;
		BotTakeoverTracker takeover;
		readonly Dictionary<OpenRA.Player, BotModules.BotFogMemory> signatureMemory = new();
		readonly Dictionary<OpenRA.Player, List<Actor>> seenActorsByOwner = new();
		readonly BotModules.MasterAiBotModuleInfo signatureInfo = new();
#if CAMEO_DEV_LOGGING

		// ALLOC-GC-01 batch 0 (e), DEV only: time and bytes of UpdateSeenMemory per window. This is a world trait, so the per-module alloc_kb
		// of BotModuleTiming cannot see it. Read by nothing but the perf line.
		readonly DevSpanWindow seenMemoryWindow = new("SEEN-MEMORY");
#endif

		internal sealed class SignatureSample
		{
			public int Tick;
			public BotModules.EnemyProfile Seen;
			public BotModules.EnemyProfile Truth;
		}

		internal static bool SignatureSampleDue(int tick, int lastTick, bool changed, int floorTicks) =>
			lastTick < 0 || changed || tick - lastTick >= Math.Max(1, floorTicks);

		internal static bool TruthCaptureReady(bool gameEnded, bool allResolved) => gameEnded;

		internal static bool SeenMemoryWanted(bool eligibleAtWorldLoad, bool consumerRegistered) =>
			eligibleAtWorldLoad && consumerRegistered;


		public AiMatchLogWriter(AiMatchLogWriterInfo info)
		{
		}

		void IWorldLoaded.WorldLoaded(World world, WorldRenderer worldRenderer)
		{
			takeover = world.WorldActor.TraitOrDefault<BotTakeoverTracker>();
			eligibleAtWorldLoad = Eligible(world.Type, world.IsReplay, world.IsLoadingGameSave, host: true);
			written = !eligibleAtWorldLoad;
		}

		void ITick.Tick(Actor self)
		{
			var world = self.World;
			if (!written && SeenMemoryWanted(eligibleAtWorldLoad, seenConsumer) && IsLogOwner() && world.WorldTick % 25 == 0)
				UpdateSeenMemory(world);
		}

		void IGameOver.GameOver(World world)
		{
			if (SeenMemoryWanted(eligibleAtWorldLoad, seenConsumer) && IsLogOwner())
				UpdateSeenMemory(world);
			written = true;
#if CAMEO_DEV_LOGGING
			if (seenMemoryWindow.Calls > 0)
				Log.Write("perf", seenMemoryWindow.TakeLine(world.WorldTick, true, System.Diagnostics.Stopwatch.Frequency));
#endif
		}
		// Log ownership in a takeover-enabled match belongs to the elected controller from
		// match start (boss_review T4 rev-2): a bound client re-elected on every synced
		// disconnect is the sole writer, so spectator connectivity — including a departed
		// spectator admin no notify can ever report — never governs the record. Every client
		// computes the same controller from synced state, so exactly one process writes.
		// Without takeover (or with no electable client left) the host writes as before.
		bool IsLogOwner()
		{
			return OwnerIsLocal(Game.IsHost, takeover != null && takeover.Enabled,
				takeover?.Controller ?? -1, Game.LocalClientId);
		}

		internal static bool OwnerIsLocal(bool host, bool takeoverEnabled, int controller, int localClientId)
		{
			if (takeoverEnabled && controller >= 0)
				return controller == localClientId;

			return host;
		}

		// A seat converted to the takeover AI is a bot for logging purposes even though
		// Player.IsBot stays false (the field is read-only engine state).
		bool IsLoggedPlayer(OpenRA.Player player)
		{
			return IsLoggableBot(player) || (takeover != null && takeover.IsTakenOver(player));
		}

		// The arsenal ledger (AI_ARCHITECTURE.md §12.3): per own actor type, created / lost / value lost / value
		// destroyed, and what it destroyed by victim type — the input of the offline fitter (CA-1b) and the
		// per-enemy-faction profiles (DESIGN.md §19.2).
		/// <summary>
		/// LC5: the ownership watchdog's distinct violations for this bot, by kind and by actor type, plus the first
		/// few violations of each kind with the holder detail (`examples`). Absent when the watchdog did not run
		/// (a match with a human, or a bot without it), so "no field" never reads as "no violations".
		/// </summary>
		internal static void AppendOwnership(StringBuilder builder, BotModules.BotOwnershipWatchdog watchdog)
		{
			if (watchdog != null)
				AppendOwnership(builder, watchdog.Passes, watchdog.Counts, watchdog.CountsByType, watchdog.ExamplesByKind);
		}

		internal static void AppendOwnership(StringBuilder builder, int checks,
			IReadOnlyDictionary<BotModules.BotOwnershipViolation, int> counts,
			IReadOnlyDictionary<(BotModules.BotOwnershipViolation Kind, string Type), int> byType,
			IReadOnlyDictionary<BotModules.BotOwnershipViolation, List<(int Tick, string Type, uint ActorId, string Detail)>> examples = null)
		{
			AppendObjectPropertyStart(builder, "ownership");
			AppendNumber(builder, "checks", checks, true);
			foreach (var kind in Enum.GetValues<BotModules.BotOwnershipViolation>())
				AppendNumber(builder, SnakeCase(kind.ToString()), counts.GetValueOrDefault(kind));

			AppendArrayPropertyStart(builder, "by_type");
			var i = 0;
			foreach (var ((kind, type), count) in byType.OrderByDescending(kv => kv.Value)
				.ThenBy(kv => kv.Key.Kind).ThenBy(kv => kv.Key.Type, StringComparer.Ordinal))
			{
				if (i++ > 0)
					builder.Append(',');

				AppendObjectStart(builder);
				AppendString(builder, "kind", SnakeCase(kind.ToString()), true);
				AppendString(builder, "type", type);
				AppendNumber(builder, "units", count);
				builder.Append('}');
			}

			builder.Append(']');
			AppendArrayPropertyStart(builder, "examples");
			i = 0;
			if (examples != null)
				foreach (var (kind, list) in examples.OrderBy(kv => kv.Key))
					foreach (var e in list.OrderBy(e => e.Tick).ThenBy(e => e.Type, StringComparer.Ordinal).ThenBy(e => e.ActorId))
					{
						if (i++ > 0)
							builder.Append(',');

						AppendObjectStart(builder);
						AppendString(builder, "kind", SnakeCase(kind.ToString()), true);
						AppendNumber(builder, "tick", e.Tick);
						AppendString(builder, "type", e.Type);
						AppendNumber(builder, "actor_id", (long)e.ActorId);
						AppendString(builder, "detail", e.Detail);
						builder.Append('}');
					}

			builder.Append("]}");
		}

		/// <summary>
		/// DESIGN §19.6: what the order gate did for this bot — orders refused (another module held the unit), preempted
		/// (an emergency took it), conflicts (watch mode: would have been refused), crossed orders (two modules ordered one
		/// unit inside the window), plus the module pairs. Written only for bots with a lease registry (genericbot).
		/// </summary>
		internal static void AppendOrderGate(StringBuilder builder, ModularBot bot)
		{
			if (bot == null)
				return;

			var g = bot.OrderGate;
			AppendObjectPropertyStart(builder, "order_gate");
			AppendNumber(builder, "refused", g.Refused, true);
			AppendNumber(builder, "preempted", g.Preempted);
			AppendNumber(builder, "conflicts", g.Conflicts);
			AppendNumber(builder, "crossed", g.Crossed);
			AppendNumber(builder, "unattributed", g.Unattributed);
			AppendNumber(builder, "dropped_full_queue", bot.DroppedOrders);
			AppendArrayPropertyStart(builder, "pairs");
			var i = 0;
			foreach (var ((issuer, holder, verdict), n) in g.Pairs.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key.Issuer, StringComparer.Ordinal))
			{
				if (i++ > 0)
					builder.Append(',');

				AppendObjectStart(builder);
				AppendString(builder, "issuer", issuer ?? "", true);
				AppendString(builder, "holder", holder ?? "");
				AppendString(builder, "verdict", SnakeCase(verdict.ToString()));
				AppendNumber(builder, "orders", n);
				builder.Append('}');
			}

			builder.Append(']');
			AppendArrayPropertyStart(builder, "crossed_pairs");
			i = 0;
			foreach (var ((first, second), n) in g.CrossedPairs.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key.First, StringComparer.Ordinal))
			{
				if (i++ > 0)
					builder.Append(',');

				AppendObjectStart(builder);
				AppendString(builder, "first", first, true);
				AppendString(builder, "then", second);
				AppendNumber(builder, "orders", n);
				builder.Append('}');
			}

			builder.Append("]}");
		}

		static string SnakeCase(string pascal) =>
			string.Concat(pascal.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

		internal static void AppendArsenal(StringBuilder builder, BotArsenalLedger ledger, bool first = false)
		{
			AppendArrayPropertyStart(builder, "arsenal", first);
			if (ledger != null)
			{
				var i = 0;
				foreach (var (type, e) in ledger.Ordered())
				{
					if (i++ > 0)
						builder.Append(',');
					AppendObjectStart(builder);
					AppendString(builder, "type", type, true);
					AppendNumber(builder, "created", e.Created);
					AppendNumber(builder, "lost", e.Lost);
					AppendNumber(builder, "lost_value", e.LostValue);
					AppendNumber(builder, "killed_value", e.KilledValue);
					AppendObjectPropertyStart(builder, "killed_by_victim");
					var j = 0;
					foreach (var (victim, value) in e.KilledValueByVictim.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal))
						AppendNumber(builder, victim, value, j++ == 0);
					builder.Append("}}");
				}
			}

			builder.Append(']');
		}

		internal const string StatsTimelineFields = "tick,earned,spent,army_value,assets_value,kills_cost,deaths_cost,banked,idle_queues";

		// Discipline telemetry (AI_DEEP_RESEARCH.md §13 item 1): player-level production queues that could build
		// something but have nothing queued. Humans leave factories idle; a strong bot should not. Building-level
		// queues (per-factory production) are not counted.
		static int IdleQueues(OpenRA.Player player)
		{
			var idle = 0;
			foreach (var q in player.PlayerActor.TraitsImplementing<ProductionQueue>())
				if (q.Enabled && !q.AllQueued().Any() && q.BuildableItems().Any())
					idle++;

			return idle;
		}

		internal static void AppendStatsTimeline(StringBuilder builder, IReadOnlyList<int[]> timeline, bool first = false)
		{
			AppendString(builder, "stats_timeline_fields", StatsTimelineFields, first);
			AppendArrayPropertyStart(builder, "stats_timeline");
			if (timeline != null)
				for (var i = 0; i < timeline.Count; i++)
				{
					if (i > 0)
						builder.Append(',');
					builder.Append('[').Append(string.Join(",", timeline[i].Select(v => v.ToString(CultureInfo.InvariantCulture)))).Append(']');
				}

			builder.Append(']');
		}

		internal static bool CaptureReady(IEnumerable<WinState> loggedStates, bool openTakeoverSeats)
		{
			return !openTakeoverSeats && loggedStates.All(s => s != WinState.Undefined);
		}

		bool OpenTakeoverSeats()
		{
			return takeover != null && takeover.HasOpenSeats;
		}

		static int LoggedTeam(World world, BotTakeoverTracker tracker, OpenRA.Player player)
		{
			// Lobby teams live on client rows: a departed takeover seat's row is gone, so the
			// tracker's load-time snapshot (lobby teams for every slot incl. bots, boss_review
			// T2) is the source of truth when mounted. Without it, the live row still serves.
			if (tracker != null)
				return tracker.TeamOfPlayer(player);

			return world.LobbyInfo.ClientWithIndex(player.ClientIndex)?.Team ?? player.PlayerReference.Team;
		}

		internal static bool Eligible(WorldType type, bool replay, bool loadingSave, bool host)
		{
			return type == WorldType.Regular && !replay && !loadingSave && host;
		}

		// Stable, anonymous within-match key. PlayerReference.Name can be map-authored,
		// so never persist it even when it looks like a lobby slot.
		internal static string SeatKey(World world, OpenRA.Player player) =>
			"seat_" + (Array.IndexOf(world.Players, player) + 1).ToString(CultureInfo.InvariantCulture);

		// Preserve the fog-honest source, independent of development logging.
		void UpdateSeenMemory(World world)
		{
#if CAMEO_DEV_LOGGING
			var seenStart = System.Diagnostics.Stopwatch.GetTimestamp();
			var seenBytes = GC.GetAllocatedBytesForCurrentThread();
#endif
			var players = world.Players.Where(IsEligiblePlayer).ToArray();

			// BWM step 5 slice 3 (row bwm_team_log_memory): an observer that is a bot with the row on reads that bot's own memory (the team table where the board serves), so it has no second memory
			// here; the world walk below is built only when some observer still needs its own.
			var populatedBuckets = false;
			try
			{
				foreach (var observer in players)
				{
					if (observer.Shroud == null)
						continue;
					if (BotMemoryOf(observer) != null)
					{
						signatureMemory.Remove(observer);
						continue;
					}

					if (!populatedBuckets)
					{
						populatedBuckets = true;
						PopulateSeenActorBuckets(world);
					}

					if (!signatureMemory.TryGetValue(observer, out var memory))
						signatureMemory[observer] = memory = new BotModules.BotFogMemory(observer, signatureInfo);
					foreach (var enemy in players)
					{
						if (enemy == observer || enemy.AlliedPlayersMask.Overlaps(observer.PlayerMask))
							continue;

						IEnumerable<Actor> actors = seenActorsByOwner.TryGetValue(enemy, out var bucket) ? bucket : Array.Empty<Actor>();
						memory.Observe(enemy, actors, world.WorldTick);
					}
				}
			}
			finally
			{
				// Observe consumes each bucket synchronously and keeps observation records.
				if (populatedBuckets)
					foreach (var bucket in seenActorsByOwner.Values)
					{
						bucket.Clear();
						if (bucket.Capacity > BotModules.BotActorBuckets.RetainCapacity)
							bucket.Capacity = 0;
					}
			}
#if CAMEO_DEV_LOGGING
			seenMemoryWindow.Add(world.WorldTick, System.Diagnostics.Stopwatch.GetTimestamp() - seenStart, GC.GetAllocatedBytesForCurrentThread() - seenBytes);
			if (seenMemoryWindow.Due(world.WorldTick))
				Log.Write("perf", seenMemoryWindow.TakeLine(world.WorldTick, false, System.Diagnostics.Stopwatch.Frequency));
#endif
		}

		void PopulateSeenActorBuckets(World world)
		{
			foreach (var actor in world.Actors)
			{
				if (!actor.IsInWorld || actor.IsDead || !actor.Info.HasTraitInfo<IOccupySpaceInfo>())
					continue;

				if (!seenActorsByOwner.TryGetValue(actor.Owner, out var bucket))
					seenActorsByOwner.Add(actor.Owner, bucket = new List<Actor>());

				bucket.Add(actor);
			}
		}

		internal static bool SignatureChanged(BotModules.EnemyProfile a, BotModules.EnemyProfile b) =>
			a.FactionName != b.FactionName || a.ArmyValue != b.ArmyValue || a.InfantryValue != b.InfantryValue ||
			a.VehicleValue != b.VehicleValue || a.AirValue != b.AirValue || a.NavalValue != b.NavalValue ||
			a.DefenceValue != b.DefenceValue || a.BuildingCount != b.BuildingCount ||
			a.HarvesterCount != b.HarvesterCount || a.KnownRegions != b.KnownRegions;

		// Read-only seam into the same fog-honest seen buffer ProfileOf consumes
		// (seam ACK ACK_2026-10-16_context_opponent_seam_devin.md, bound shape).
		IReadOnlyCollection<BotModules.ObservedActor> BotModules.IAiSeenProfileSource.SeenActorsOf(
			OpenRA.Player observer, OpenRA.Player enemy) =>
			BotMemoryOf(observer) is { } botMemory ? botMemory.Remembered(enemy)
				: signatureMemory.TryGetValue(observer, out var memory) ? memory.Remembered(enemy) : null;

		// BWM step 5 slice 3: the memory a bot observer already keeps (null = row off or ablated, not a bot, no snapshot yet, not fogged: the caller keeps the old own-memory path).
		internal static BotModules.BotFogMemory BotMemoryOf(OpenRA.Player observer) =>
			observer.PlayerActor?.TraitOrDefault<BotModules.MasterAiBotModule>()?.LogMemory;

		void BotModules.IAiSeenProfileSource.EnableSeenMemory() => seenConsumer = true;

		internal static BotModules.EnemyProfile ProfileOf(IEnumerable<BotModules.ObservedActor> actors)
		{
			var p = new BotModules.EnemyProfile();
			var regions = new HashSet<(int, int)>();
			foreach (var a in actors)
			{
				if (a.Combat)
				{
					p.ArmyValue += a.Value;
					if (a.Aircraft) p.AirValue += a.Value;
					else
					{
						if (a.Infantry) p.InfantryValue += a.Value;
						if (a.Vehicle) p.VehicleValue += a.Value;
						if (a.Naval) p.NavalValue += a.Value;
					}
				}
				if (a.Defence) p.DefenceValue += a.Value;
				if (a.Building) p.BuildingCount++;
				if (a.Harvester) p.HarvesterCount++;
				p.LastSeenTick = Math.Max(p.LastSeenTick, a.LastSeenTick);
				regions.Add((a.Location.X / 8, a.Location.Y / 8));
			}
			p.KnownRegions = regions.Count;
			return p;
		}

		internal static void AppendOpponentSignature(StringBuilder builder, string seat,
			BotModules.EnemyProfile profile, string trueFaction, string outcome, BotModules.EnemyProfile truth = null, int tick = 0)
		{
			AppendObjectStart(builder);
			AppendString(builder, "seat", seat, true);
			AppendNumber(builder, "tick", tick);
			builder.Append(",\"seen\":");
			if (profile == null) builder.Append("null");
			else
			{
				builder.Append('{');
				AppendString(builder, "faction", profile.FactionName ?? "", true);
				AppendNumber(builder, "army_value", profile.ArmyValue);
				AppendNumber(builder, "infantry_value", profile.InfantryValue);
				AppendNumber(builder, "vehicle_value", profile.VehicleValue);
				AppendNumber(builder, "air_value", profile.AirValue);
				AppendNumber(builder, "naval_value", profile.NavalValue);
				AppendNumber(builder, "defence_value", profile.DefenceValue);
				AppendNumber(builder, "building_count", profile.BuildingCount);
				AppendNumber(builder, "harvester_count", profile.HarvesterCount);
				AppendNumber(builder, "known_regions", profile.KnownRegions);
				AppendNumber(builder, "last_seen_tick", profile.LastSeenTick);
				builder.Append('}');
			}
			AppendObjectPropertyStart(builder, "truth");
			AppendString(builder, "faction", trueFaction, true);
			AppendString(builder, "outcome", outcome);
			truth ??= new BotModules.EnemyProfile();
			AppendNumber(builder, "army_value", truth.ArmyValue);
			AppendNumber(builder, "infantry_value", truth.InfantryValue);
			AppendNumber(builder, "vehicle_value", truth.VehicleValue);
			AppendNumber(builder, "air_value", truth.AirValue);
			AppendNumber(builder, "naval_value", truth.NavalValue);
			AppendNumber(builder, "defence_value", truth.DefenceValue);
			AppendNumber(builder, "building_count", truth.BuildingCount);
			AppendNumber(builder, "harvester_count", truth.HarvesterCount);
			AppendNumber(builder, "known_regions", truth.KnownRegions);
			AppendNumber(builder, "last_seen_tick", truth.LastSeenTick);
			builder.Append('}').Append('}');
		}

		static void AppendSeats(StringBuilder builder, World world)
		{
			AppendArrayPropertyStart(builder, "seats");
			var players = world.Players.Where(IsEligiblePlayer).ToArray();
			for (var i = 0; i < players.Length; i++)
			{
				if (i > 0) builder.Append(',');
				var p = players[i];
				AppendObjectStart(builder);
				AppendString(builder, "seat", SeatKey(world, p), true);
				AppendString(builder, "faction", p.Faction.InternalName);
				AppendString(builder, "home", $"{p.HomeLocation.X},{p.HomeLocation.Y}");
				builder.Append('}');
			}
			builder.Append(']');
		}

		static void AppendRelationships(StringBuilder builder, World world, BotTakeoverTracker tracker, OpenRA.Player subject, string property, bool allies, bool first = false)
		{
			AppendArrayPropertyStart(builder, property, first);
			// Evaluate stances from the masks assigned at world creation rather than
			// Player.IsAlliedWith: once the match resolves, decided players report
			// Spectating (WinState != Undefined) and IsAlliedWith short-circuits to
			// ally on non-mission maps, which would record every loser as an ally.
			var relationships = world.Players
				.Where(IsEligiblePlayer)
				.Where(p => p != subject && p.AlliedPlayersMask.Overlaps(subject.PlayerMask) == allies)
				.OrderBy(p => SeatKey(world, p), StringComparer.Ordinal)
				.ToArray();

			for (var i = 0; i < relationships.Length; i++)
			{
				if (i > 0)
					builder.Append(',');

				var player = relationships[i];
				var team = LoggedTeam(world, tracker, player);
				AppendObjectStart(builder);
				AppendString(builder, "seat", SeatKey(world, player), true);
				if (player.IsBot)
					AppendString(builder, "bot_type", player.BotType ?? "");
				AppendString(builder, "faction", player.Faction.InternalName);
				AppendString(builder, "home", $"{player.HomeLocation.X},{player.HomeLocation.Y}");
				if (player.IsBot)
				{
					AppendNumber(builder, "team", team);
					AppendNumber(builder, "handicap", player.Handicap);
				}
				AppendString(builder, "outcome", Outcome(player.WinState));
				builder.Append('}');
			}

			builder.Append(']');
		}

		internal static void AppendPersonalitySummary(StringBuilder builder, AiMatchLogRecorder recorder)
		{
			AppendString(builder, "personality", recorder?.LastObservedPersonality ?? "");
			AppendNumber(builder, "personality_switches", recorder?.PersonalitySwitches ?? 0);
		}

		internal static void AppendTimeline(StringBuilder builder, IReadOnlyList<AiMatchLogPersonalityTransition> timeline, bool first = false)
		{
			AppendArrayPropertyStart(builder, "personality_timeline", first);
			if (timeline != null)
				for (var i = 0; i < timeline.Count; i++)
				{
					if (i > 0)
						builder.Append(',');
					AppendObjectStart(builder);
					AppendNumber(builder, "tick", timeline[i].Tick, true);
					AppendString(builder, "personality", timeline[i].Personality);
					builder.Append('}');
				}

			builder.Append(']');
		}

		internal static void AppendCompositionTimeline(StringBuilder builder, IReadOnlyList<AiMatchLogCompositionTransition> timeline, bool first = false)
		{
			AppendArrayPropertyStart(builder, "composition_timeline", first);
			if (timeline != null)
				for (var i = 0; i < timeline.Count; i++)
				{
					if (i > 0)
						builder.Append(',');
					AppendObjectStart(builder);
					AppendNumber(builder, "tick", timeline[i].Tick, true);
					AppendString(builder, "composition", timeline[i].Composition);
					builder.Append('}');
				}

			builder.Append(']');
		}

		internal static void AppendEpisodeTimeline(StringBuilder builder, IReadOnlyList<AiMatchLogEpisodeTransition> timeline, bool first = false)
		{
			AppendArrayPropertyStart(builder, "episode_timeline", first);
			if (timeline != null)
				for (var i = 0; i < timeline.Count; i++)
				{
					if (i > 0)
						builder.Append(',');
					AppendObjectStart(builder);
					AppendNumber(builder, "tick", timeline[i].Tick, true);
					AppendString(builder, "personality", timeline[i].Personality);
					AppendString(builder, "composition", timeline[i].Composition);
					AppendNumber(builder, "kills_cost", timeline[i].KillsCost);
					AppendNumber(builder, "deaths_cost", timeline[i].DeathsCost);
					builder.Append('}');
				}

			builder.Append(']');
		}

		internal static bool IsEligiblePlayer(OpenRA.Player player)
		{
			// Player.NonCombatant only applies to map-side players: the lobby-client
			// branch of the Player ctor ignores it, so a map-declared inert slot
			// (e.g. the ai_duel referee) occupied by a real client keeps its intent
			// only in PlayerReference. Honor the declared flag here so such slots
			// never leak into opponents/allies and break the 1v1 contract.
			// Map-declared bots are never Playable (only lobby clients are), but a
			// headless bot-vs-bot match still fights real opponents, so IsBot
			// admits them where Playable cannot.
			return !player.NonCombatant && !player.PlayerReference.NonCombatant && (player.Playable || player.IsBot);
		}

		// Map-declared bots are real bot players even when they are not playable lobby slots.
		// Same declared-intent rule as IsEligiblePlayer: a lobby-occupied slot ignores
		// Player.NonCombatant, so PlayerReference.NonCombatant is what keeps an inert
		// bot slot (or a hypothetical declared-noncombatant bot) out of the log.
		internal static bool IsLoggableBot(OpenRA.Player player)
		{
			return player.IsBot && !player.NonCombatant && !player.PlayerReference.NonCombatant;
		}

		static string Outcome(WinState state)
		{
			return state switch
			{
				WinState.Won => "won",
				WinState.Lost => "lost",
				_ => "undecided"
			};
		}

		internal static void AppendObjectStart(StringBuilder builder) { builder.Append('{'); }

		internal static void AppendObjectPropertyStart(StringBuilder builder, string name, bool first = false)
		{
			if (!first)
				builder.Append(',');
			builder.Append('"').Append(name).Append("\":{");
		}

		internal static void AppendArrayPropertyStart(StringBuilder builder, string name, bool first = false)
		{
			if (!first)
				builder.Append(',');
			builder.Append('"').Append(name).Append("\":[");
		}

		internal static void AppendString(StringBuilder builder, string name, string value, bool first = false)
		{
			if (!first)
				builder.Append(',');
			builder.Append('"').Append(name).Append("\":\"");
			AppendEscaped(builder, value ?? "");
			builder.Append('"');
		}

		internal static void AppendNumber(StringBuilder builder, string name, int value, bool first = false)
		{
			if (!first)
				builder.Append(',');
			builder.Append('"').Append(name).Append("\":")
				.Append(value.ToString(CultureInfo.InvariantCulture));
		}

		internal static void AppendNumber(StringBuilder builder, string name, long value, bool first = false)
		{
			if (!first)
				builder.Append(',');
			builder.Append('"').Append(name).Append("\":")
				.Append(value.ToString(CultureInfo.InvariantCulture));
		}

		internal static void AppendNumber(StringBuilder builder, string name, double value, bool first = false)
		{
			if (!first)
				builder.Append(',');
			builder.Append('"').Append(name).Append("\":")
				.Append(value.ToString(CultureInfo.InvariantCulture));
		}

		internal static void AppendBoolean(StringBuilder builder, string name, bool value, bool first = false)
		{
			if (!first)
				builder.Append(',');
			builder.Append('"').Append(name).Append("\":")
				.Append(value ? "true" : "false");
		}

		static void AppendEscaped(StringBuilder builder, string value)
		{
			foreach (var c in value)
			{
				switch (c)
				{
					case '\\': builder.Append("\\\\"); break;
					case '"': builder.Append("\\\""); break;
					case '\b': builder.Append("\\b"); break;
					case '\f': builder.Append("\\f"); break;
					case '\n': builder.Append("\\n"); break;
					case '\r': builder.Append("\\r"); break;
					case '\t': builder.Append("\\t"); break;
					default:
						if (char.IsControl(c))
							builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
						else
							builder.Append(c);
						break;
				}
			}
		}
	}
}
