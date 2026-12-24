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
using System.Linq;
using System.Text;
using OpenRA.Graphics;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[TraitLocation(SystemActors.World)]
	[Desc("L3 read proof (DEV only; LEARN_READINESS_02_PLAN, gate step 4): one queued JSONL file per game, learn_read_proof_<uid>.jsonl. At load: per bot seat, the snapshot",
		"status and hash and every knob the snapshot holds with its four scope values. At game end: every knob the seat read through the learned seam, in the LEARN_COUNCIL",
		"step-3 shape (read, value, value_changed, clamp_hit) plus the prior, the value as played and value != prior. Record-only: no order, no synced state, no decision input.")]
	public sealed class LearnReadProofWriterDevInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) { return new LearnReadProofWriterDev(); }
	}

	public sealed class LearnReadProofWriterDev : IWorldLoaded, IGameOver, INotifyActorDisposing
	{
		internal const string Schema = "cameo-learn-read";

		AiQueuedJsonlWriter writer;
		string uid;
		bool done;
		internal readonly AiLogStreamReceipt StreamReceipt = new();
		StringBuilder expected = new();
		internal string TakeProof()
		{
			var text = expected.ToString();
			expected = null;
			return text;
		}

		internal int ProofRows { get; private set; }
		internal bool EndComplete { get; private set; }

		void WriteProof(string line)
		{
			if (writer.TryWrite(line))
				expected.Append(line).Append('\n');
		}

		// LEARN-READ-END-GAP-01: the bot seats are fixed once at load. The end phase reads this list and does not re-test
		// Player.Spectating, which is true for any player with a decided WinState, so every end row used to be skipped.
		readonly List<BotSeat> botSeats = new List<BotSeat>();

		sealed class BotSeat
		{
			public string Seat;
			public LearnAllBotModule Module;
		}

		// FIFTH-SCOPE-SHADOW-01: the player actor of every bot seat, in the order of botSeats. Read once, at game end, for the map row.
		readonly List<Actor> botPlayerActors = new List<Actor>();

		void IWorldLoaded.WorldLoaded(World world, WorldRenderer renderer)
		{
			if (!world.WorldActor.Trait<CameoLogHub>().Sink.Enabled)
				return;

			if (!AiMatchLogWriter.Eligible(world.Type, world.IsReplay, world.IsLoadingGameSave, Game.IsHost))
				return;

			uid = world.LobbyInfo.GlobalSettings.GameUid;
			if (!LearnAllExposure.ValidName(uid))
				return;

			try
			{
				writer = new AiQueuedJsonlWriter("learn_read_proof_" + uid + ".jsonl", "learn_read_proof", receipt: StreamReceipt);
				CaptureBotSeats(world);
				WritePhase(world, "load");
				writer.Flush(world.WorldTick);
			}

			// Fail closed: any fault loses the proof, never the world load.
			catch (Exception e)
			{
				writer?.Close(world.WorldTick);
				writer = null;
				Log.Write("debug", "WARNING learn_read_proof: unavailable: " + e.GetType().Name + ": " + e.Message);
			}
		}

		void IGameOver.GameOver(World world)
		{
			if (writer == null || done)
				return;

			done = true;
			try
			{
				// Terminal protocol, as the sibling DEV writers: hand over the rows so far and drain, write the end rows, then hand them over with the
				// final record and drain again. A refusal, a worker failure or an incomplete drain is logged, never silent.
				writer.BeginTerminal(world.WorldTick);
				WritePhase(world, "end");

				// The end rows are handed over before the map row is tried: a refused map row marks the writer failed, and a failed writer drops its batch.
				writer.Flush(world.WorldTick, finalRecord: true);
				WriteMapRow(world);
				writer.EndTerminal(world.WorldTick);
				ProofRows = writer.Records;
				EndComplete = writer.Complete;
				StreamReceipt.Seal();
				if (!writer.Complete)
					Log.Write("debug", "WARNING learn_read_proof: end phase incomplete: records=" + writer.Records + ", failed=" + writer.Failed);

				Log.Write("debug", "Learn read proof: records=" + writer.Records + ", failed=" + writer.Failed);
			}
			catch (Exception e)
			{
				Log.Write("debug", "WARNING learn_read_proof: end phase terminated: " + e.GetType().Name + ": " + e.Message);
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

		// Load time only: WinState is still undefined here, so Spectating is false for every bot seat. The end phase reads botSeats and never re-tests it.
		void CaptureBotSeats(World world)
		{
			botSeats.Clear();
			botPlayerActors.Clear();
			foreach (var p in world.Players)
			{
				if (!(p.IsBot && !p.NonCombatant && !p.Spectating))
					continue;

				// Join keys of the exposure record (Sonnet R1): game_id = the same uid, seat = LearnAllExposure.SeatId (0-based player index).
				var seat = LearnAllExposure.SeatId(Array.IndexOf(world.Players, p));
				botSeats.Add(new BotSeat { Seat = seat, Module = p.PlayerActor.TraitsImplementing<LearnAllBotModule>().FirstOrDefault() });
				botPlayerActors.Add(p.PlayerActor);
			}
		}

		void WritePhase(World world, string phase)
		{
			foreach (var entry in botSeats)
			{
				var module = entry.Module;
				var seat = entry.Seat;
				if (module == null)
				{
					WriteProof(SeatRow(world, phase, seat, null, 0, 0));
					continue;
				}

				// Load: the knobs the snapshot holds (what a read WOULD return). End: the knobs the seat actually read.
				var knobs = phase == "load" ? module.SnapshotKnobs() : module.ReadNotes.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
				var nonPrior = 0;
				var rows = new List<string>(knobs.Count);
				foreach (var key in knobs)
				{
					module.ReadNotes.TryGetValue(key, out var note);
					rows.Add(KnobRow(world, phase, seat, module, key, note, out var differs));
					if (differs)
						nonPrior++;
				}

				WriteProof(SeatRow(world, phase, seat, module, knobs.Count, nonPrior));
				foreach (var row in rows)
					WriteProof(row);

				// M904-SUMMARY-ROW-01: the unit roll fractions, which have no note per type.
				if (phase == "end" && module.FractionReads.Passes > 0)
					WriteProof(FamilyRow(world, phase, seat, module.FractionReads));
			}
		}

		string SeatRow(World world, string phase, string seat, LearnAllBotModule module, int knobs, int nonPrior)
		{
			var b = Start(world, "seat", phase, seat);
			AiMatchLogWriter.AppendBoolean(b, "module", module != null);
			if (module != null)
			{
				AiMatchLogWriter.AppendBoolean(b, "enabled", !module.IsTraitDisabled);
				AiMatchLogWriter.AppendString(b, "personality", module.ReadProofPersonality);
				AiMatchLogWriter.AppendString(b, "snapshot_status", module.LoadStatus);
				AiMatchLogWriter.AppendString(b, "snapshot_hash", module.PolicyHash);
				AiMatchLogWriter.AppendNumber(b, "knobs", knobs);
				AiMatchLogWriter.AppendNumber(b, "value_differs_from_prior", nonPrior);
				AiMatchLogWriter.AppendNumber(b, "read_knobs", module.ReadNotes.Count);
				AiMatchLogWriter.AppendNumber(b, "read_overflow", module.ReadNoteOverflow);
			}

			b.Append('}');
			return b.ToString();
		}

		// One knob family. A type without a row of its own was read with the neutral value; own_rows_dropped > 0 = some held or changed types have no row.
		string FamilyRow(World world, string phase, string seat, LearnReadFamily family)
		{
			var b = Start(world, "family", phase, seat);
			AiMatchLogWriter.AppendString(b, "key", LearnReadFamily.FractionPrefix + "*");
			AiMatchLogWriter.AppendNumber(b, "types", family.Types);
			AiMatchLogWriter.AppendNumber(b, "passes", family.Passes);
			AiMatchLogWriter.AppendNumber(b, "reads", family.Reads);
			AiMatchLogWriter.AppendNumber(b, "in_table_types", family.InTableTypes);
			AiMatchLogWriter.AppendNumber(b, "differing_types", family.DifferingTypes);
			AiMatchLogWriter.AppendNumber(b, "own_rows", family.OwnRows);
			AiMatchLogWriter.AppendNumber(b, "own_rows_dropped", family.OwnRowsDropped);
			AiMatchLogWriter.AppendNumber(b, "first_tick", family.FirstTick);
			AiMatchLogWriter.AppendNumber(b, "last_tick", family.LastTick);
			b.Append('}');
			return b.ToString();
		}

		// One knob. value_differs_from_prior: the value as played differs from the clamped prior (Resolve readers), or the learned permille is not neutral (direct readers).
		string KnobRow(World world, string phase, string seat, LearnAllBotModule module, string key, LearnAllBotModule.LearnReadNote note, out bool differs)
		{
			var b = Start(world, "knob", phase, seat);
			AiMatchLogWriter.AppendString(b, "key", key);
			var inSnapshot = module.TryReadScopes(key, out var g, out var own, out var enemyEff, out var style, out var scoped);
			AiMatchLogWriter.AppendBoolean(b, "in_snapshot", inSnapshot);
			AiMatchLogWriter.AppendNumber(b, "scope_global", g);
			AiMatchLogWriter.AppendNumber(b, "scope_own", own);
			AiMatchLogWriter.AppendNumber(b, "scope_enemy_eff", enemyEff);
			AiMatchLogWriter.AppendNumber(b, "scope_style", style);
			AiMatchLogWriter.AppendNumber(b, "scope_value", scoped);

			AiMatchLogWriter.AppendBoolean(b, "read", note != null);
			if (note == null)
			{
				differs = scoped != LearnAllMath.One;
				AiMatchLogWriter.AppendBoolean(b, "value_differs_from_prior", differs);
				b.Append('}');
				return b.ToString();
			}

			differs = note.HasResolved ? note.Resolved != Math.Clamp(note.Prior, note.Min, Math.Max(note.Min, note.Max)) : note.Permille != LearnAllMath.One;
			AiMatchLogWriter.AppendNumber(b, "reads", note.Reads);
			AiMatchLogWriter.AppendBoolean(b, "in_table", note.InTable);
			AiMatchLogWriter.AppendNumber(b, "value", note.Permille);
			AiMatchLogWriter.AppendNumber(b, "value_first", note.FirstPermille);
			AiMatchLogWriter.AppendBoolean(b, "value_changed", note.ValueChanged);
			AiMatchLogWriter.AppendBoolean(b, "clamp_hit", note.ClampHits > 0);
			AiMatchLogWriter.AppendNumber(b, "clamp_hits", note.ClampHits);
			AiMatchLogWriter.AppendBoolean(b, "resolved_by_seam", note.HasResolved);
			if (note.HasResolved)
			{
				AiMatchLogWriter.AppendNumber(b, "prior", note.Prior);
				AiMatchLogWriter.AppendNumber(b, "min", note.Min);
				AiMatchLogWriter.AppendNumber(b, "max", note.Max);
				AiMatchLogWriter.AppendNumber(b, "resolved", note.Resolved);
				if (note.PriorShift != 0)
					AiMatchLogWriter.AppendNumber(b, "prior_shift", note.PriorShift);

				AiMatchLogWriter.AppendBoolean(b, "resolved_changed", note.ResolvedChanged);
			}

			AiMatchLogWriter.AppendBoolean(b, "value_differs_from_prior", differs);
			AiMatchLogWriter.AppendNumber(b, "first_tick", note.FirstTick);
			AiMatchLogWriter.AppendNumber(b, "last_tick", note.LastTick);
			b.Append('}');
			return b.ToString();
		}

		StringBuilder Start(World world, string kind, string phase, string seat)
		{
			var b = new StringBuilder(512);
			AiMatchLogWriter.AppendObjectStart(b);
			AiMatchLogWriter.AppendString(b, "schema", Schema, true);
			AiMatchLogWriter.AppendNumber(b, "version", 1);
			AiMatchLogWriter.AppendString(b, "kind", kind);
			AiMatchLogWriter.AppendString(b, "phase", phase);
			AiMatchLogWriter.AppendString(b, "game_id", uid);
			AiMatchLogWriter.AppendNumber(b, "tick", world.WorldTick);
			AiMatchLogWriter.AppendString(b, "seat", seat);
			return b;
		}

		// FIFTH-SCOPE-SHADOW-01: one row per game, at game end only (the providers build their vectors after this trait's world load, and the
		// exposure rows are written at game end too). Shadow only: the seats' raw map vectors compared field by field, no name or id, R fixed at 1000.
		void WriteMapRow(World world)
		{
			try
			{
				WriteProof(MapRow(world));
			}

			// Fail closed: a fault loses the map row, never the seat and knob rows already handed over.
			catch (Exception e)
			{
				Log.Write("debug", "WARNING learn_read_proof: map row unavailable: " + e.GetType().Name + ": " + e.Message);
			}
		}

		string MapRow(World world)
		{
			var vectors = new List<OpenRA.Mods.CA.Traits.BotModules.ContextFeatureVector>(botPlayerActors.Count);
			foreach (var playerActor in botPlayerActors)
				vectors.Add(MapScopeShadowDev.VectorOf(playerActor));

			var b = Start(world, "map", "end", "");
			MapScopeShadowDev.AppendRow(b, vectors, LearnAllExposure.FeatureContractVersion, LearnAllExposure.FeatureContractHash);
			b.Append('}');
			return b.ToString();
		}
	}
}
