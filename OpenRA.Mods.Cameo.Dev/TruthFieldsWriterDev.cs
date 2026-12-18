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
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using OpenRA.Graphics;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[TraitLocation(SystemActors.World)]
	[Desc("L9 truth fields (DEV only; LEARN_READINESS_02_PLAN_ADDENDUM_01 section C, gaps G4 and row 11): the true state that the bot's estimates and memories are scored against, offline.",
		"One queued file per game, cameo-ai-truth-<key>.jsonl (own schema 'cameo-truth', so the player-event validator is untouched). Every sample tick: per seat the true value per region",
		"(army, defence, anti-air, economy, production and tech, the same flags and the same value as the bot's region memory), the army centre, and the garrisons with their true anti-air value;",
		"per bot seat and enemy the REMEMBERED value per region in the same index space. Every contact tick: the first moment an enemy group stands next to a seat's buildings (arrival truth).",
		"Record-only: no order, no synced state, no decision input. No bot module reads the file; a release build has no such trait.")]
	public sealed class TruthFieldsWriterDevInfo : TraitInfo
	{
		[Desc("Ticks between truth samples (region truth, region memory, army centre, garrisons). Same period as the player sample.")]
		public readonly int SampleIntervalTicks = 750;

		[Desc("Ticks between enemy-contact checks.")]
		public readonly int ContactIntervalTicks = 150;

		[Desc("An enemy unit within this many cells of a building of a seat counts as in contact with that seat.")]
		public readonly int ContactRadiusCells = 12;

		[Desc("Enemy combat units of one seat needed near one seat's buildings for a contact row.")]
		public readonly int ContactMinUnits = 3;

		[Desc("Regions written per seat and sample (largest total value first); the rest is counted in 'truncated'.")]
		public readonly int RegionRowCap = 64;

		[Desc("Garrisoned buildings listed per seat and sample (largest value first).")]
		public readonly int GarrisonRowCap = 24;

		[Desc("Buildings per seat kept as contact anchors (largest value first).")]
		public readonly int AnchorCap = 48;

		[Desc("Contact rows written per seat pair for the whole game.")]
		public readonly int ContactRowsPerPair = 64;

		public override object Create(ActorInitializer init) { return new TruthFieldsWriterDev(this); }
	}

	public sealed class TruthFieldsWriterDev : IWorldLoaded, ITick, IGameOver, INotifyActorDisposing
	{
		internal const string Schema = "cameo-truth";

		// Order of the five values of one region, in every row of this file.
		const int Army = 0;
		const int Defence = 1;
		const int AntiAir = 2;
		const int Economy = 3;
		const int ProdTech = 4;

		sealed class TruthClass
		{
			public int Value;
			public int Cost;
			public bool Building;
			public bool Combat;
			public bool Defence;
			public bool AntiAir;
			public bool Economy;
			public bool ProdTech;
		}

		sealed class SeatTruth
		{
			public OpenRA.Player Player;
			public int Index;
			public string Seat;
			public MasterAiBotModule Master;
			public int Units;
			public long ArmyValue;
			public long SumX;
			public long SumY;
			public readonly Dictionary<int, int[]> Regions = new();
			public readonly List<(int Value, uint Id, CPos Cell, string Name)> BuildingScratch = new();
			public readonly List<(uint Id, CPos Cell, string Name)> Anchors = new();
		}

		sealed class Pair
		{
			public int Count;
			public long Value;
			public long SumX;
			public long SumY;
			public long BestDistance = long.MaxValue;
			public CPos AnchorCell;
			public string AnchorName;
			public bool Active;
			public int Misses;
			public int Rows;
		}

		readonly TruthFieldsWriterDevInfo info;
		readonly Dictionary<ActorInfo, TruthClass> classes = new();
		readonly List<SeatTruth> seats = new();
		readonly Dictionary<(int Defender, int Enemy), Pair> pairs = new();
		readonly List<(int Value, int Passengers, int Aa, uint Id, CPos Cell)> garrisonScratch = new();
		AiQueuedJsonlWriter writer;
		MasterAiBotModuleInfo masterInfo;
		World world;
		string uid;
		bool done;
		bool anchorsSeeded;

		// L9 review R1 (Fable): the 5 ms claim is measured here (a World trait is not timed by the bot-module spike gate). One truth_cost row at game over.
		const long OverMicros = 5000;
		long sampleMaxUs, contactMaxUs;
		int sampleCalls, sampleOver, contactCalls, contactOver;

		public TruthFieldsWriterDev(TruthFieldsWriterDevInfo info)
		{
			this.info = info;
		}

		void IWorldLoaded.WorldLoaded(World world, WorldRenderer renderer)
		{
			if (!world.WorldActor.Trait<CameoLogHub>().Sink.Enabled)
				return;

			if (info.SampleIntervalTicks <= 0 || info.ContactIntervalTicks <= 0)
				return;

			if (!AiMatchLogWriter.Eligible(world.Type, world.IsReplay, world.IsLoadingGameSave, Game.IsHost))
				return;

			uid = world.LobbyInfo.GlobalSettings.GameUid;
			if (string.IsNullOrEmpty(uid) || uid.Length > 128)
				return;

			this.world = world;
			try
			{
				var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uid))).ToLowerInvariant();
				writer = new AiQueuedJsonlWriter("cameo-ai-truth-" + key + ".jsonl", "truth");

				for (var i = 0; i < world.Players.Length; i++)
				{
					var p = world.Players[i];
					if (!AiMatchLogWriter.IsEligiblePlayer(p))
						continue;

					var master = p.PlayerActor.TraitsImplementing<MasterAiBotModule>().FirstOrDefault();
					masterInfo ??= master?.Info;
					seats.Add(new SeatTruth { Player = p, Index = i, Seat = AiMatchLogWriter.SeatKey(world, p), Master = master });
				}

				// Classification needs the bot rules (aircraft queue names, defence target types). A game with no master AI at all falls back to the defaults.
				masterInfo ??= new MasterAiBotModuleInfo();
			}

			// Fail closed: any fault loses the truth file, never the world load.
			catch (Exception e)
			{
				writer?.Close(world.WorldTick);
				writer = null;
				Log.Write("debug", "Truth fields unavailable: " + e.GetType().Name);
			}
		}

		void ITick.Tick(Actor self)
		{
			if (writer == null || done || self.World.IsGameOver)
				return;

			var tick = self.World.WorldTick;
			if (tick <= 0)
				return;

			try
			{
				if (tick % info.ContactIntervalTicks == 0)
				{
					var started = Stopwatch.GetTimestamp();
					ContactCheck(tick);
					Note(started, ref contactMaxUs, ref contactCalls, ref contactOver);
				}

				if (tick % info.SampleIntervalTicks == 0)
				{
					var started = Stopwatch.GetTimestamp();
					Sample(tick);
					Note(started, ref sampleMaxUs, ref sampleCalls, ref sampleOver);
					writer.Flush(tick);
				}
			}

			// Fail closed: a sampling fault ends the channel, never the game.
			catch (Exception e)
			{
				done = true;
				writer?.Close(tick);
				writer = null;
				Log.Write("debug", "Truth fields terminated: " + e.GetType().Name);
			}
		}

		void IGameOver.GameOver(World world)
		{
			if (writer == null || done)
				return;

			done = true;
			try
			{
				if (world.WorldTick > 0 && world.WorldTick % info.SampleIntervalTicks != 0)
				{
					var started = Stopwatch.GetTimestamp();
					Sample(world.WorldTick);
					Note(started, ref sampleMaxUs, ref sampleCalls, ref sampleOver);
				}

				WriteCost(world.WorldTick);
				writer.Flush(world.WorldTick);
				Log.Write("debug", "Truth fields: records=" + writer.Records + ", failed=" + writer.Failed);
			}
			catch (Exception e)
			{
				Log.Write("debug", "Truth fields final sample failed: " + e.GetType().Name);
			}

			writer.Close(world.WorldTick);
			writer = null;
			AiLogWriteQueue.FlushSharedForGameEnd(); // bounded drain, as the sibling DEV writers do
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			done = true;
			writer?.Close(self.World.WorldTick); // hand-off only, never a drain
			writer = null;
		}

		// The classification of one actor type, built once. The flags are the ones the bot's own region memory uses (BotFogMemory.Classify, so the two cannot drift);
		// Value is the value the memory stores (ObservedValue), Cost the true price.
		TruthClass ClassOf(ActorInfo ai)
		{
			if (classes.TryGetValue(ai, out var c))
				return c;

			var observed = BotFogMemory.Classify(ai, 0, default, default, 0, masterInfo);
			var targetsDefence = false;
			foreach (var t in ai.TraitInfos<ITargetableInfo>())
			{
				if (t.GetTargetTypes().Overlaps(masterInfo.DefenceTargetTypes))
				{
					targetsDefence = true;
					break;
				}
			}

			c = new TruthClass
			{
				Value = observed.Value,
				Cost = ai.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0,
				Building = observed.Building,
				Combat = observed.Combat,
				Defence = BotDefenceTest.IsStaticDefence(observed.Building, ai.HasTraitInfo<AttackBaseInfo>(), targetsDefence),
				AntiAir = observed.AntiAir,
				Economy = observed.Harvester || observed.Refinery,
				ProdTech = observed.Production || observed.Tech
			};

			classes[ai] = c;
			return c;
		}

		static void Note(long startedTimestamp, ref long maxUs, ref int calls, ref int over)
		{
			var us = (Stopwatch.GetTimestamp() - startedTimestamp) * 1000000 / Stopwatch.Frequency;
			calls++;
			if (us > maxUs)
				maxUs = us;
			if (us >= OverMicros)
				over++;
		}

		// One row at game over: the largest time and the number of calls at or over 5 ms for the two world-trait passes (the per-sample and the per-contact pass).
		void WriteCost(int tick)
		{
			var b = Start("truth_cost", tick, "");
			AiMatchLogWriter.AppendNumber(b, "sample_calls", sampleCalls);
			AiMatchLogWriter.AppendNumber(b, "sample_max_us", (int)Math.Min(sampleMaxUs, int.MaxValue));
			AiMatchLogWriter.AppendNumber(b, "sample_over_5ms", sampleOver);
			AiMatchLogWriter.AppendNumber(b, "contact_calls", contactCalls);
			AiMatchLogWriter.AppendNumber(b, "contact_max_us", (int)Math.Min(contactMaxUs, int.MaxValue));
			AiMatchLogWriter.AppendNumber(b, "contact_over_5ms", contactOver);
			b.Append('}');
			writer.TryWrite(b.ToString());
		}

		// The index space the truth is written in: the first bot seat's published region memory. Null when no bot seat has one yet.
		// Accepted in review (Fable, e10bbc2c): every RegionMemory accessor (SetRegions included) syncs the zone generation first and the generation only counts up, so this DEV read
		// only moves the bot's own next sync earlier; it writes nothing the bot would not have written itself.
		(RegionMemory Space, SeatTruth Seat) ReferenceSpace()
		{
			foreach (var s in seats)
			{
				var regions = s.Master?.Situation?.Regions;
				if (regions != null)
					return (regions, s);
			}

			return (null, null);
		}

		void Sample(int tick)
		{
			var (space, spaceSeat) = ReferenceSpace();

			foreach (var s in seats)
			{
				s.Units = 0;
				s.ArmyValue = 0;
				s.SumX = 0;
				s.SumY = 0;
				s.Regions.Clear();
				s.BuildingScratch.Clear();
			}

			// One walk of the world. Garrisons have their own pass below (a trait query).
			foreach (var actor in world.Actors)
			{
				if (!actor.IsInWorld || actor.IsDead || actor.Owner == null || actor.OccupiesSpace == null)
					continue;

				var seat = SeatOf(actor.Owner);
				if (seat == null)
					continue;

				var cls = ClassOf(actor.Info);
				var cell = actor.Location;
				if (cls.Combat)
				{
					seat.Units++;
					seat.ArmyValue += cls.Value;
					seat.SumX += cell.X;
					seat.SumY += cell.Y;
				}

				if (cls.Building)
					seat.BuildingScratch.Add((cls.Value, actor.ActorID, cell, actor.Info.Name));

				if (space == null)
					continue;

				var index = space.IndexOf(cell);
				if (index < 0)
					continue;

				if (!seat.Regions.TryGetValue(index, out var values))
					seat.Regions[index] = values = new int[5];

				if (cls.Combat)
					values[Army] += cls.Value;
				if (cls.Defence)
					values[Defence] += cls.Value;
				if (cls.AntiAir)
					values[AntiAir] += cls.Value;
				if (cls.Economy)
					values[Economy] += cls.Value;
				if (cls.ProdTech)
					values[ProdTech] += cls.Value;
			}

			foreach (var s in seats)
			{
				RefreshAnchors(s);
				WriteArmyCentre(tick, s);
				if (space != null)
					WriteRegionTruth(tick, s, space, spaceSeat);
			}

			WriteGarrisons(tick);

			if (space != null)
				foreach (var s in seats)
					WriteRegionMemory(tick, s, space);
		}

		SeatTruth SeatOf(OpenRA.Player player)
		{
			foreach (var s in seats)
				if (s.Player == player)
					return s;

			return null;
		}

		// The contact anchors: the seat's most valuable buildings (value, then actor id, so the pick is stable).
		void RefreshAnchors(SeatTruth s)
		{
			s.Anchors.Clear();
			s.BuildingScratch.Sort((a, b) =>
			{
				var byValue = b.Value.CompareTo(a.Value);
				return byValue != 0 ? byValue : a.Id.CompareTo(b.Id);
			});

			for (var i = 0; i < s.BuildingScratch.Count && i < info.AnchorCap; i++)
			{
				var b = s.BuildingScratch[i];
				s.Anchors.Add((b.Id, b.Cell, b.Name));
			}
		}

		void SeedAnchors()
		{
			foreach (var s in seats)
				s.BuildingScratch.Clear();

			foreach (var actor in world.Actors)
			{
				if (!actor.IsInWorld || actor.IsDead || actor.Owner == null || actor.OccupiesSpace == null || !actor.Info.HasTraitInfo<BuildingInfo>())
					continue;

				var seat = SeatOf(actor.Owner);
				if (seat != null)
					seat.BuildingScratch.Add((ClassOf(actor.Info).Value, actor.ActorID, actor.Location, actor.Info.Name));
			}

			foreach (var s in seats)
				RefreshAnchors(s);
		}

		StringBuilder Start(string kind, int tick, string seat)
		{
			var b = new StringBuilder(512);
			AiMatchLogWriter.AppendObjectStart(b);
			AiMatchLogWriter.AppendString(b, "schema", Schema, true);
			AiMatchLogWriter.AppendNumber(b, "version", 1);
			AiMatchLogWriter.AppendString(b, "kind", kind);
			AiMatchLogWriter.AppendString(b, "game_uid", uid);
			AiMatchLogWriter.AppendNumber(b, "tick", tick);
			AiMatchLogWriter.AppendString(b, "seat", seat);
			return b;
		}

		static void Ints(StringBuilder b, params int[] values)
		{
			b.Append('[');
			for (var i = 0; i < values.Length; i++)
			{
				if (i > 0)
					b.Append(',');

				b.Append(values[i].ToString(CultureInfo.InvariantCulture));
			}

			b.Append(']');
		}

		void WriteArmyCentre(int tick, SeatTruth s)
		{
			var b = Start("army_centre", tick, s.Seat);
			AiMatchLogWriter.AppendNumber(b, "units", s.Units);
			AiMatchLogWriter.AppendNumber(b, "value", s.ArmyValue);
			AiMatchLogWriter.AppendNumber(b, "cx", s.Units > 0 ? (int)Math.Round((double)s.SumX / s.Units) : -1);
			AiMatchLogWriter.AppendNumber(b, "cy", s.Units > 0 ? (int)Math.Round((double)s.SumY / s.Units) : -1);
			b.Append('}');
			writer.TryWrite(b.ToString());
		}

		static void AppendSpace(StringBuilder b, RegionMemory space)
		{
			AiMatchLogWriter.AppendObjectPropertyStart(b, "space");
			AiMatchLogWriter.AppendBoolean(b, "zone_backed", space.ZoneBacked, true);
			AiMatchLogWriter.AppendNumber(b, "generation", space.Generation);
			AiMatchLogWriter.AppendNumber(b, "cells", space.CellCount);
			AiMatchLogWriter.AppendNumber(b, "cell_size", space.CellSize);
			AiMatchLogWriter.AppendNumber(b, "columns", space.Columns);
			AiMatchLogWriter.AppendNumber(b, "rows", space.Rows);
			b.Append('}');
		}

		static bool SameSpace(RegionMemory a, RegionMemory b) =>
			a.ZoneBacked == b.ZoneBacked && a.Generation == b.Generation && a.CellCount == b.CellCount && a.CellSize == b.CellSize;

		// True value per region: [index, centre x, centre y, army, defence, anti-air, economy, production+tech]. Non-zero regions only, largest total first.
		void WriteRegionTruth(int tick, SeatTruth s, RegionMemory space, SeatTruth spaceSeat)
		{
			var rows = new List<KeyValuePair<int, int[]>>(s.Regions);
			rows.Sort((x, y) =>
			{
				var byTotal = Total(y.Value).CompareTo(Total(x.Value));
				return byTotal != 0 ? byTotal : x.Key.CompareTo(y.Key);
			});

			var b = Start("region_truth", tick, s.Seat);
			AiMatchLogWriter.AppendString(b, "space_seat", spaceSeat.Seat);
			AppendSpace(b, space);
			AiMatchLogWriter.AppendNumber(b, "nonzero", rows.Count);
			AiMatchLogWriter.AppendNumber(b, "truncated", Math.Max(0, rows.Count - info.RegionRowCap));
			AiMatchLogWriter.AppendArrayPropertyStart(b, "regions");
			for (var i = 0; i < rows.Count && i < info.RegionRowCap; i++)
			{
				if (i > 0)
					b.Append(',');

				var centre = space.CenterOf(rows[i].Key);
				var v = rows[i].Value;
				Ints(b, rows[i].Key, centre.X, centre.Y, v[Army], v[Defence], v[AntiAir], v[Economy], v[ProdTech]);
			}

			b.Append("]}");
			writer.TryWrite(b.ToString());
		}

		static int Total(int[] v) => v[Army] + v[Defence] + v[AntiAir] + v[Economy] + v[ProdTech];

		// What a bot seat REMEMBERS of one enemy, per region, in its own published index space: [index, army, defence, anti-air, economy, production+tech, last seen tick, ever seen].
		// Written only when that space is the one the truth uses (same_space); otherwise the row carries the counts only.
		void WriteRegionMemory(int tick, SeatTruth viewer, RegionMemory truthSpace)
		{
			var memory = viewer.Master?.Situation?.Regions;
			if (memory == null)
				return;

			var same = SameSpace(memory, truthSpace);
			var rows = new List<(int Index, RegionMemory.Region Region)>();
			foreach (var kv in memory.ByEnemy.OrderBy(e => Array.IndexOf(world.Players, e.Key)))
			{
				var enemy = SeatOf(kv.Key);
				if (enemy == null)
					continue;

				rows.Clear();
				for (var i = 0; i < kv.Value.Length; i++)
				{
					var r = kv.Value[i];
					if (r != null && (r.ArmyValue | r.DefenceValue | r.AntiAirValue | r.EconomyValue | r.ProductionTechValue) != 0)
						rows.Add((i, r));
				}

				rows.Sort((x, y) =>
				{
					var byTotal = MemoryTotal(y.Region).CompareTo(MemoryTotal(x.Region));
					return byTotal != 0 ? byTotal : x.Index.CompareTo(y.Index);
				});

				var b = Start("region_memory", tick, viewer.Seat);
				AiMatchLogWriter.AppendString(b, "enemy", enemy.Seat);
				AiMatchLogWriter.AppendNumber(b, "situation_tick", viewer.Master.Situation.Tick);
				AiMatchLogWriter.AppendBoolean(b, "same_space", same);
				AiMatchLogWriter.AppendNumber(b, "known_regions", RegionMemory.CountKnown(kv.Value));
				AiMatchLogWriter.AppendNumber(b, "nonzero", rows.Count);
				AiMatchLogWriter.AppendNumber(b, "truncated", same ? Math.Max(0, rows.Count - info.RegionRowCap) : rows.Count);
				AiMatchLogWriter.AppendArrayPropertyStart(b, "regions");
				for (var i = 0; same && i < rows.Count && i < info.RegionRowCap; i++)
				{
					if (i > 0)
						b.Append(',');

					var r = rows[i].Region;
					Ints(b, rows[i].Index, r.ArmyValue, r.DefenceValue, r.AntiAirValue, r.EconomyValue, r.ProductionTechValue, r.LastSeenTick, r.EverSeen ? 1 : 0);
				}

				b.Append("]}");
				writer.TryWrite(b.ToString());
			}
		}

		static long MemoryTotal(RegionMemory.Region r) =>
			(long)r.ArmyValue + r.DefenceValue + r.AntiAirValue + r.EconomyValue + r.ProductionTechValue;

		// Garrison truth: what stands inside each garrisoned building of a seat. aa_value is the true price of the garrisoners that carry an anti-air weapon (the assumed value the
		// air module uses is scored against it). [building id, x, y, garrisoners, true value, anti-air value].
		void WriteGarrisons(int tick)
		{
			foreach (var s in seats)
			{
				garrisonScratch.Clear();
				var passengers = 0;
				long value = 0;
				long aa = 0;
				foreach (var pair in world.ActorsWithTrait<Garrisonable>())
				{
					var host = pair.Actor;
					if (!host.IsInWorld || host.IsDead || host.Owner != s.Player || host.OccupiesSpace == null || pair.Trait.GarrisonerCount == 0)
						continue;

					var hostValue = 0;
					var hostAa = 0;
					var count = 0;
					foreach (var g in pair.Trait.Garrisoners)
					{
						var cls = ClassOf(g.Info);
						count++;
						hostValue += cls.Cost;
						if (cls.AntiAir)
							hostAa += cls.Cost;
					}

					passengers += count;
					value += hostValue;
					aa += hostAa;
					garrisonScratch.Add((hostValue, count, hostAa, host.ActorID, host.Location));
				}

				garrisonScratch.Sort((x, y) =>
				{
					var byValue = y.Value.CompareTo(x.Value);
					return byValue != 0 ? byValue : x.Id.CompareTo(y.Id);
				});

				var b = Start("garrison", tick, s.Seat);
				AiMatchLogWriter.AppendNumber(b, "buildings", garrisonScratch.Count);
				AiMatchLogWriter.AppendNumber(b, "garrisoners", passengers);
				AiMatchLogWriter.AppendNumber(b, "value", value);
				AiMatchLogWriter.AppendNumber(b, "aa_value", aa);
				AiMatchLogWriter.AppendNumber(b, "truncated", Math.Max(0, garrisonScratch.Count - info.GarrisonRowCap));
				AiMatchLogWriter.AppendArrayPropertyStart(b, "list");
				for (var i = 0; i < garrisonScratch.Count && i < info.GarrisonRowCap; i++)
				{
					if (i > 0)
						b.Append(',');

					var g = garrisonScratch[i];
					Ints(b, (int)g.Id, g.Cell.X, g.Cell.Y, g.Passengers, g.Value, g.Aa);
				}

				b.Append("]}");
				writer.TryWrite(b.ToString());
			}
		}

		// Arrival truth. Every contact tick: for each (defender seat, enemy seat) pair, how many enemy combat units stand within the contact radius of one of the defender's anchor
		// buildings. The first time it reaches ContactMinUnits a row is written; the pair re-arms after two checks with fewer.
		void ContactCheck(int tick)
		{
			if (seats.Count < 2)
				return;

			// The first check runs before the first sample has chosen any anchor: one light walk gives the early rushes their anchors.
			if (!anchorsSeeded)
			{
				anchorsSeeded = true;
				SeedAnchors();
			}

			foreach (var pair in pairs.Values)
			{
				pair.Count = 0;
				pair.Value = 0;
				pair.SumX = 0;
				pair.SumY = 0;
				pair.BestDistance = long.MaxValue;
			}

			var radiusSquared = (long)info.ContactRadiusCells * info.ContactRadiusCells;
			foreach (var actor in world.ActorsHavingTrait<AttackBase>())
			{
				if (!actor.IsInWorld || actor.IsDead || actor.Owner == null || actor.OccupiesSpace == null)
					continue;

				var enemy = SeatOf(actor.Owner);
				if (enemy == null)
					continue;

				var cls = ClassOf(actor.Info);
				if (!cls.Combat)
					continue;

				var cell = actor.Location;
				foreach (var defender in seats)
				{
					if (defender == enemy || defender.Player.RelationshipWith(enemy.Player) != PlayerRelationship.Enemy)
						continue;

					var bestDistance = long.MaxValue;
					var bestAnchor = default((uint Id, CPos Cell, string Name));
					foreach (var anchor in defender.Anchors)
					{
						var dx = (long)anchor.Cell.X - cell.X;
						var dy = (long)anchor.Cell.Y - cell.Y;
						var d = dx * dx + dy * dy;
						if (d < bestDistance)
						{
							bestDistance = d;
							bestAnchor = anchor;
						}
					}

					if (bestDistance > radiusSquared)
						continue;

					var key = (defender.Index, enemy.Index);
					if (!pairs.TryGetValue(key, out var state))
						pairs[key] = state = new Pair();

					state.Count++;
					state.Value += cls.Value;
					state.SumX += cell.X;
					state.SumY += cell.Y;
					if (bestDistance < state.BestDistance)
					{
						state.BestDistance = bestDistance;
						state.AnchorCell = bestAnchor.Cell;
						state.AnchorName = bestAnchor.Name;
					}
				}
			}

			foreach (var kv in pairs)
			{
				var state = kv.Value;
				if (state.Count >= info.ContactMinUnits)
				{
					state.Misses = 0;
					if (!state.Active)
					{
						state.Active = true;
						if (state.Rows < info.ContactRowsPerPair)
						{
							state.Rows++;
							WriteContact(tick, kv.Key.Defender, kv.Key.Enemy, state);
						}
					}
				}
				else if (state.Active && ++state.Misses >= 2)
					state.Active = false;
			}

			writer.Flush(tick);
		}

		void WriteContact(int tick, int defenderIndex, int enemyIndex, Pair state)
		{
			var defender = seats.First(s => s.Index == defenderIndex);
			var enemy = seats.First(s => s.Index == enemyIndex);
			var b = Start("enemy_contact", tick, defender.Seat);
			AiMatchLogWriter.AppendString(b, "enemy", enemy.Seat);
			AiMatchLogWriter.AppendNumber(b, "units", state.Count);
			AiMatchLogWriter.AppendNumber(b, "value", state.Value);
			AiMatchLogWriter.AppendNumber(b, "cx", (int)Math.Round((double)state.SumX / state.Count));
			AiMatchLogWriter.AppendNumber(b, "cy", (int)Math.Round((double)state.SumY / state.Count));
			AiMatchLogWriter.AppendString(b, "anchor", state.AnchorName);
			AiMatchLogWriter.AppendNumber(b, "anchor_x", state.AnchorCell.X);
			AiMatchLogWriter.AppendNumber(b, "anchor_y", state.AnchorCell.Y);
			b.Append('}');
			writer.TryWrite(b.ToString());
		}
	}
}
