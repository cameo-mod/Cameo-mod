#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using OpenRA.Graphics;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[TraitLocation(SystemActors.World)]
	[Desc("Bounded private-bytes/GC telemetry channel (FINDINGS S8): periodic per-game " +
		"cameo-ai-memory-*.jsonl rows so a post-hoc growth curve exists for watchdog kills. " +
		"Record-only observation of process/GC counters plus per-bot retention probes; " +
		"no orders, no synced-state writes, no gameplay effects.")]
	public sealed class AiMemoryTelemetryDevInfo : TraitInfo, Requires<AiMemoryTelemetryInfo>
	{
		public override object Create(ActorInitializer init) { return new AiMemoryTelemetryDev(); }
	}

	public sealed class AiMemoryTelemetryDev : IWorldLoaded, ITick, IGameOver, INotifyActorDisposing
	{
		// MEM-LEAK-03 (b): the menu (shellmap) world is sampled too, so an idle menu period has a curve.
		// Bounded: at most MenuWorldFileCap menu files per process, each capped at MenuRecordCap rows and MenuByteCap bytes.
		internal const int MenuWorldFileCap = 64;
		internal const int MenuRecordCap = 4096;
		internal const long MenuByteCap = 8L * 1024 * 1024;

		// MEM-LEAK-03 (b): fixed ring of bounded metadata records and weak references to every world this process loaded (sim thread only).
		// The records retain identity and disposal ticks, never a strong World reference.
		internal const int WorldRingSize = 32;
		sealed class WorldRingEntry
		{
			public readonly WeakReference<World> World;
			public string GameUid;
			public readonly string Map;
			public int DisposeTick = -1;
			public int DisposedAtGameSequence;

			public WorldRingEntry(World world, string gameUid, string map)
			{
				World = new WeakReference<World>(world);
				GameUid = gameUid;
				Map = map;
			}
		}

		static readonly WorldRingEntry[] WorldRing = new WorldRingEntry[WorldRingSize];
		static int gameSequence;
		static int worldRingNext;
		static int menuWorlds;

		int sampleIntervalTicks;
		AiQueuedJsonlWriter writer;
		Process process;
		string uid;
		string worldKind;
		bool ended;
		WorldRingEntry trackedWorld;

		static WorldRingEntry TrackWorld(World world, string gameUid, string map)
		{
			var tracked = new WorldRingEntry(world, gameUid, map);
			WorldRing[worldRingNext] = tracked;
			worldRingNext = (worldRingNext + 1) % WorldRingSize;
			return tracked;
		}

		internal static string MenuUid(int processId, long startUtcTicks, int sequence) =>
			"menu-" + processId.ToString(System.Globalization.CultureInfo.InvariantCulture)
			+ "-" + startUtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture)
			+ "-" + sequence.ToString(System.Globalization.CultureInfo.InvariantCulture);

		void IWorldLoaded.WorldLoaded(World world, WorldRenderer renderer)
		{
			if (!world.WorldActor.Trait<OpenRA.Mods.CA.Traits.CameoLogHub>().Sink.Enabled)
				return;

			// SPRITE-COUNT-01: one row per world load, the menu world included.
			OpenRA.Mods.Cameo.Graphics.SpriteCountDev.Report(world);

			sampleIntervalTicks = world.WorldActor.Info.TraitInfo<AiMemoryTelemetryInfo>().SampleIntervalTicks;
			if (sampleIntervalTicks <= 0)
				return;

			var menu = world.Type == WorldType.Shellmap;
			if (!menu)
				gameSequence++;
			trackedWorld = TrackWorld(world, menu ? "menu" : null, world.Map.Title);
			if (menu)
			{
				// The menu world has no GameUid and is not host-gated; it gets a per-process key instead.
				if (menuWorlds >= MenuWorldFileCap)
					return;
			}
			else
			{
				if (!AiMatchLogWriter.Eligible(world.Type, world.IsReplay, world.IsLoadingGameSave, Game.IsHost))
					return;

				uid = world.LobbyInfo.GlobalSettings.GameUid;
				if (string.IsNullOrEmpty(uid) || uid.Length > 128)
					return;
				trackedWorld.GameUid = uid;
			}

			try
			{
				var directory = Path.Combine(Platform.SupportDir, "Logs");
				Directory.CreateDirectory(directory);
				process = Process.GetCurrentProcess();
				if (menu)
				{
					uid = MenuUid(process.Id, process.StartTime.ToUniversalTime().Ticks, ++menuWorlds);
					worldKind = "menu";
				}
				else
					worldKind = "game";

				var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uid))).ToLowerInvariant();
				writer = menu
					? new AiQueuedJsonlWriter($"cameo-ai-memory-menu-{key}.jsonl", "memory", MenuByteCap, MenuRecordCap)
					: new AiQueuedJsonlWriter($"cameo-ai-memory-{key}.jsonl", "memory");
			}
			// Fail closed on any setup fault — Process/GC APIs may throw beyond IO
			// (platform-not-supported, access-denied variants); telemetry must never
			// prevent a world from loading.
			catch (Exception e)
			{
				writer?.Close(0);
				writer = null;
				Log.Write("debug", "Memory telemetry unavailable: " + e.GetType().Name);
				return;
			}

			Sample(world);
		}

		void ITick.Tick(Actor self)
		{
			if (writer == null || ended)
				return;

			if (self.World.WorldTick % sampleIntervalTicks != 0)
				return;

			Sample(self.World);
		}

		void Sample(World world)
		{
			try
			{
				SampleUnsafe(world);
			}
			// Fail closed: a sampling fault ends the channel, never the game.
			catch (Exception e)
			{
				ended = true;
				writer?.Close(world.WorldTick);
				writer = null;
				Log.Write("debug", "Memory telemetry terminated after a sampling error: " + e.GetType().Name);
			}
		}

		void SampleUnsafe(World world)
		{
			process.Refresh();
			var gc = GC.GetGCMemoryInfo();
			var b = new StringBuilder(1024);
			AiMatchLogWriter.AppendObjectStart(b);
			AiMatchLogWriter.AppendString(b, "schema", "cameo-memory", true);
			AiMatchLogWriter.AppendNumber(b, "version", 2);
			AiMatchLogWriter.AppendString(b, "game_uid", uid);
			AiMatchLogWriter.AppendString(b, "world_kind", worldKind);
			AiMatchLogWriter.AppendNumber(b, "tick", world.WorldTick);
			AiMatchLogWriter.AppendNumber(b, "timestep", world.Timestep);
			AiMatchLogWriter.AppendNumber(b, "private_bytes", process.PrivateMemorySize64);
			AiMatchLogWriter.AppendNumber(b, "working_set_bytes", process.WorkingSet64);
			AiMatchLogWriter.AppendNumber(b, "paged_bytes", process.PagedMemorySize64);
			AiMatchLogWriter.AppendNumber(b, "virtual_bytes", process.VirtualMemorySize64);
			AiMatchLogWriter.AppendNumber(b, "gc_total_memory_bytes", GC.GetTotalMemory(false));
			AiMatchLogWriter.AppendNumber(b, "gc_heap_bytes", gc.HeapSizeBytes);
			AiMatchLogWriter.AppendNumber(b, "gc_fragmented_bytes", gc.FragmentedBytes);
			AiMatchLogWriter.AppendNumber(b, "gc_committed_bytes", gc.TotalCommittedBytes);
			AiMatchLogWriter.AppendNumber(b, "gc_memory_load_bytes", gc.MemoryLoadBytes);
			AiMatchLogWriter.AppendNumber(b, "gc_high_load_threshold_bytes", gc.HighMemoryLoadThresholdBytes);
			AiMatchLogWriter.AppendNumber(b, "gc_promoted_bytes", gc.PromotedBytes);
			AiMatchLogWriter.AppendNumber(b, "gc_pinned_objects", gc.PinnedObjectsCount);
			AiMatchLogWriter.AppendNumber(b, "gc_finalization_pending", gc.FinalizationPendingCount);
			AiMatchLogWriter.AppendNumber(b, "gc_gen0_collections", GC.CollectionCount(0));
			AiMatchLogWriter.AppendNumber(b, "gc_gen1_collections", GC.CollectionCount(1));
			AiMatchLogWriter.AppendNumber(b, "gc_gen2_collections", GC.CollectionCount(2));

			AiMatchLogWriter.AppendArrayPropertyStart(b, "gc_generation_bytes");
			var firstGen = true;
			foreach (var g in gc.GenerationInfo)
			{
				if (!firstGen)
					b.Append(',');
				firstGen = false;
				b.Append(g.SizeAfterBytes);
			}

			b.Append(']');

			var actorCount = 0;
			foreach (var actor in world.Actors)
				if (actor.IsInWorld)
					actorCount++;
			AiMatchLogWriter.AppendNumber(b, "world_actors", actorCount);

			// Worlds this process loaded that the GC has not collected; disposed ones are retained by a root.
			var worldsAlive = 0;
			var worldsDisposedAlive = 0;
			var firstDisposedWorld = true;
			AiMatchLogWriter.AppendArrayPropertyStart(b, "disposed_worlds");
			foreach (var entry in WorldRing)
			{
				if (entry == null || !entry.World.TryGetTarget(out var w))
					continue;

				worldsAlive++;
				if (!w.Disposing)
					continue;

				worldsDisposedAlive++;
				if (!firstDisposedWorld)
					b.Append(',');
				firstDisposedWorld = false;
				AiMatchLogWriter.AppendObjectStart(b);
				AiMatchLogWriter.AppendString(b, "game_uid", entry.GameUid ?? "unknown", true);
				AiMatchLogWriter.AppendString(b, "map", entry.Map);
				AiMatchLogWriter.AppendNumber(b, "dispose_tick", entry.DisposeTick);
				AiMatchLogWriter.AppendNumber(b, "age_games", Math.Max(0, gameSequence - entry.DisposedAtGameSequence));
				b.Append('}');
			}
			b.Append(']');

			AiMatchLogWriter.AppendNumber(b, "worlds_alive", worldsAlive);
			AiMatchLogWriter.AppendNumber(b, "worlds_disposed_alive", worldsDisposedAlive);

			// MEM-NATIVE-01: the sprite sheets of this world's cache (with the cross-map pool: every game's, so growth shows).
			// 4 bytes per pixel for both sheet types: each sheet is uploaded as an RGBA8 texture.
			OpenRA.Mods.Cameo.Graphics.SpriteCountDev.SheetTotals(world.Map.Sequences.SpriteCache,
				out var sheets32, out var bytes32, out var sheetsIndexed, out var bytesIndexed);
			AiMatchLogWriter.AppendNumber(b, "sprite_sheets", sheets32 + sheetsIndexed);
			AiMatchLogWriter.AppendNumber(b, "sprite_sheet_bytes", bytes32 + bytesIndexed);

			AiMatchLogWriter.AppendArrayPropertyStart(b, "bots");
			var firstBot = true;
			foreach (var player in world.Players.Where(AiMatchLogWriter.IsLoggableBot))
			{
				var probes = player.PlayerActor.TraitsImplementing<OpenRA.Mods.CA.Traits.IAiMemoryTelemetryProbe>();
				var emitted = false;
				foreach (var probe in probes)
				{
					foreach (var pair in probe.MemoryProbeCounts)
					{
						if (!emitted)
						{
							if (!firstBot)
								b.Append(',');
							firstBot = false;
							emitted = true;
							AiMatchLogWriter.AppendObjectStart(b);
							AiMatchLogWriter.AppendString(b, "seat", AiMatchLogWriter.SeatKey(world, player), true);
						}

						AiMatchLogWriter.AppendNumber(b, pair.Key, pair.Value);
					}
				}

				if (emitted)
					b.Append('}');
			}

			b.Append(']');
			b.Append('}');
			// MEM-LEAK-03 (Fable N2): a refused row (cap reached or stream failed) ends the channel, so no further rows are built.
			if (!writer.TryWrite(b.ToString()))
			{
				ended = true;
				writer.Close(world.WorldTick);
				writer = null;
				return;
			}

			writer.Flush(world.WorldTick); // PERF-SPK-01: one non-blocking hand-off per sample
		}

		void IGameOver.GameOver(World world)
		{
			if (writer == null || ended)
				return;

			ended = true;
			Sample(world);
			writer?.Close(world.WorldTick); writer = null; AiLogWriteQueue.FlushSharedForGameEnd(); // no terminal row here; bounded drain as the siblings do
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			if (trackedWorld != null)
			{
				trackedWorld.DisposeTick = self.World.WorldTick;
				trackedWorld.DisposedAtGameSequence = gameSequence;
			}
			ended = true;
			writer?.Close(self.World.WorldTick); writer = null; // hand-off only, never a drain
		}
	}
}
