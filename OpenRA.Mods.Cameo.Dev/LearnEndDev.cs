// SPDX-License-Identifier: GPL-3.0-or-later
// LEARN-EVERY-GAME L2a. This assembly is built only by the DEV target.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	internal sealed class LearnEndDev
	{
		static readonly string SessionId = Guid.NewGuid().ToString("N");
		static long ordinal;
		readonly long order = Interlocked.Increment(ref ordinal);
		readonly LearnProcessDev identity = LearnProcessDev.Current;
		readonly List<int> bots = new();
		readonly List<int> humans = new();
		readonly List<int> emitted = new();
		readonly bool replay, saved, host;
		readonly int cap;
		readonly string uid, file, build, launch;
		string generation, policy, snapshot, matches, exposure;
		bool closed, complete, writeFault;
		long faults;
		bool? naval;
		int dropped;
		long seq;
		internal readonly AiLogStreamReceipt MatchReceipt = new();
		internal readonly Dictionary<int, TrainConcedeGate.Detail> Concessions = new();
		internal readonly AiLogStreamReceipt ExposureReceipt = new();

		internal string Generation => generation;
		internal string Policy => policy;
		internal string Snapshot => snapshot;

		LearnEndDev(World w, string name)
		{
			uid = w.LobbyInfo.GlobalSettings.GameUid;
			file = name;
			build = Environment.GetEnvironmentVariable("CAMEO_LEARN_BUILD_SHA256");
			launch = Environment.GetEnvironmentVariable("CAMEO_LEARN_LAUNCH_ID");
			host = Game.IsHost;
			replay = w.IsReplay;
			saved = w.IsLoadingGameSave;
			cap = w.WorldActor.TraitOrDefault<TimeLimitManager>()?.TimeLimit ?? 0;
			for (var i = 0; i < w.Players.Length; i++)
			{
				var p = w.Players[i];
				if (!AiMatchLogWriterDev.IsEligiblePlayer(p))
					continue;

				(p.IsBot ? bots : humans).Add(i);
			}
		}

		internal static LearnEndDev Begin(World w, string name)
		{
			if (w.Type != WorldType.Regular || !Game.IsHost || w.IsReplay ||
				!Guid.TryParseExact(w.LobbyInfo.GlobalSettings.GameUid, "D", out _))
				return null;

			var end = new LearnEndDev(w, name);
			w.AddFrameEndTask(end.Bind);
			// LEARN-LOAD-RECORD-01: one level deeper than ObserveBasis, which Bind queues behind the map providers, so the basis has been read. End of world tick 1.
			w.AddFrameEndTask(x => x.AddFrameEndTask(end.PublishLoad));
			// World raises this after every IGameOver writer has finished, before disposal.
			w.GameOver += () => end.Finish(w, false);
			return end;
		}

		void Bind(World w)
		{
			try
			{
				foreach (var i in bots)
				{
					var actor = w.Players[i].PlayerActor;
					var module = actor.TraitsImplementing<LearnAllBotModule>().FirstOrDefault();
					if (module == null || module.LoadStatus != "loaded" ||
						(policy != null && (generation != module.GenerationId || policy != module.PolicyHash || snapshot != module.SnapshotSha256)))
					{
						Fault();
						return;
					}

					generation = module.GenerationId;
					policy = module.PolicyHash;
					snapshot = module.SnapshotSha256;
				}

				// Map providers may themselves have queued a frame-end initialization.
				w.AddFrameEndTask(ObserveBasis);
			}
			catch (Exception) { Fault(); }
		}

		void ObserveBasis(World w)
		{
			try
			{
				foreach (var i in bots)
				{
					var provider = w.Players[i].PlayerActor.TraitsImplementing<IBotMapFeatures>().FirstOrDefault();
					var vector = provider?.MapFeatures;
					if (vector == null || !vector.Fields.TryGetValue("water_share_permille", out var water)
						|| (naval.HasValue && naval.Value != water.Present))
					{
						Fault();
						return;
					}

					naval = water.Present;
				}
			}
			catch (Exception) { Fault(); }
		}

		// LEARN-LOAD-RECORD-01: what this process holds at the start, from the same sources as the end record, so the two can be compared. A missing value is null.
		// Written at the end of the first world tick: the map providers build their vector there, so the naval basis does not exist any earlier.
		void PublishLoad(World w)
		{
			try
			{
				var loadSeq = w.WorldActor.TraitOrDefault<LearnAllExposureWriterDev>()?.LoadSeq;
				var record = LearnProcessDev.LoadRecord(identity, launch, uid, SessionId, loadSeq, naval, build);
				WriteRecord(Path.Combine(Platform.SupportDir, "Logs"), "learn_load_" + uid + ".json", record);
			}
			catch (Exception e)
			{
				Log.Write("debug", "LEARN-LOAD skipped " + uid + " " + e.GetType().Name);
			}
		}

		void WriteRecord<T>(string root, string name, T record)
		{
			Directory.CreateDirectory(root);
			var path = Path.Combine(root, name);
			var temp = path + "." + SessionId + "." + order + ".tmp";
			var created = false;
			try
			{
				using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
				{
					created = true;
					JsonSerializer.Serialize(output, record);
					output.Flush(true);
				}

				File.Move(temp, path);
				created = false;
			}
			finally
			{
				if (created)
					File.Delete(temp);
			}
		}

		internal void Matches(string text) => matches = text;
		internal void Emitted(int i) => emitted.Add(i);
		internal void Exposures(long loadSeq, List<string> lines, int rejected)
		{
			seq = loadSeq;
			dropped = rejected;
			complete = true;
			if (lines.Count > 0)
				exposure = string.Join("\n", lines) + "\n";
		}

		internal void Fault()
		{
			writeFault = true;
			faults++;
		}

		static bool Digest(string s) => s?.Length == 64 && s.All(c => char.IsAsciiDigit(c) || (c >= 'a' && c <= 'f'));

		internal void Finish(World w, bool aborted)
		{
			if (closed || replay)
				return;

			closed = true;
			try
			{
				Publish(w, aborted);
			}
			catch (Exception e)
			{
				Log.Write("debug", "LEARN-END skipped " + uid + " " + e.GetType().Name);
			}
			finally
			{
				matches = exposure = null;
			}
		}

		void Publish(World w, bool aborted)
		{
			MatchReceipt.Seal();
			ExposureReceipt.Seal();
			var left = MatchReceipt.TryGetSettled(out var mr);
			var right = ExposureReceipt.TryGetSettled(out var er);
			var settled = left && right;
			var basic = settled && complete && mr.Clean && (exposure == null ? er.Attempted == 0 : er.Clean);
			var root = Path.Combine(Platform.SupportDir, "Logs");
			var expName = "learn_all_exposure_" + uid + ".jsonl";
			(long Offset, long Bytes, int Rows, string Hash) m = default, e = default;
			string start = null;
			if (basic && !aborted && matches != null && file == Path.GetFileName(file))
			{
				try
				{
					m = LearnRangeDev.Verify(Path.Combine(root, file), matches, false);
					if (exposure != null)
						e = LearnRangeDev.Verify(Path.Combine(root, expName), exposure, true);

					using var first = JsonDocument.Parse(matches[..matches.IndexOf('\n')]);
					start = first.RootElement.GetProperty("recorded_utc").GetString();
				}
				catch (Exception) { Fault(); }
			}

			var proofWriter = w.WorldActor.TraitOrDefault<LearnReadProofWriterDev>();
			AiLogStreamSnapshot pr = default;
			var proofSettled = proofWriter != null && proofWriter.StreamReceipt.TryGetSettled(out pr);
			var proofName = "learn_read_proof_" + uid + ".jsonl";
			var proofReason = aborted ? "aborted" : proofWriter == null ? "no_producer" : !proofSettled ? "unsettled" :
				!pr.Clean || !proofWriter.EndComplete ? "writer_incomplete" : proofWriter.ProofRows == 0 ? "no_rows" : null;
			(long Offset, long Bytes, int Rows, string Hash) proofRange = default;
			if (proofReason == null)
			{
				try
				{
					proofRange = LearnRangeDev.Verify(Path.Combine(root, proofName), proofWriter.TakeProof(), true);
					if (proofRange.Rows != proofWriter.ProofRows)
						proofReason = "row_count";
				}
				catch (Exception) { proofReason = "readback"; }
			}

			var sealedProof = proofReason == null;
			var primary = basic && !writeFault && start != null && m.Rows > 0 && e.Rows == emitted.Count;
			var roster = bots.Concat(humans).ToArray();
			var wins = roster.Where(i => w.Players[i].WinState == WinState.Won).ToArray();
			var losses = roster.Where(i => w.Players[i].WinState == WinState.Lost).ToArray();
			var resolved = roster.Length > 1 && wins.Length + losses.Length == roster.Length;
			var result = replay ? "replay" : saved ? "save-loaded" : aborted || !resolved ? "aborted" : wins.Length == 0 ? "draw" : "decided";
			var timed = cap > 0 && w.WorldTick >= cap;
			var natural = !timed && (result == "decided" || result == "draw");
			var counts = LearnProcessDev.Counts(settled && complete && !aborted, faults, dropped, mr, er, roster.Length, emitted.Count);
			var ok = identity.Id.HasValue && counts.Errors == 0 && counts.Discards == 0 &&
				natural && host && bots.Count != 0 && basic && !writeFault && dropped == 0 &&
				naval.HasValue && Digest(policy) && Digest(snapshot) && Digest(build) && start != null &&
				m.Rows == roster.Length && e.Rows == emitted.Count && emitted.All(bots.Contains);

			var conceded = losses.Where(Concessions.ContainsKey).ToArray();
			var record = new
			{
				version = 2, game_uid = uid, session_id = SessionId, session_order = order, session_start = start,
				process_id = identity.Id, process_start_utc_ticks = identity.StartUtcTicks,
				learning_error_count = counts.Errors, learning_discard_count = counts.Discards,
				load_seq = complete ? (long?)seq : null, bot_indices = bots, human_indices = humans,
				build_sha256 = build, mod_version = Game.ModData.Manifest.Metadata.Version,
				feature_version = LearnAllExposure.FeatureContractVersion, feature_sha256 = LearnAllExposure.FeatureContractHash,
				naval_basis = naval, generation_id = generation, policy_hash = policy, snapshot_sha256 = snapshot,
				flavor = "DEV", regular_host = host, replay, loaded_save = saved, result, won_indices = wins, lost_indices = losses,
				status = ok ? "ok" : "skipped", end_reason = natural ? "natural" : timed ? "time_limit" : result,
				conceded_indices = conceded, concessions = conceded.Select(i => Concessions[i]).ToArray(),
				matches_settled = left, exposure_settled = right,
				matches_failed = left ? (long?)mr.Failed : null, matches_refused = left ? (long?)mr.Refused : null,
				exposure_failed = right ? (long?)er.Failed : null, exposure_refused = right ? (long?)er.Refused : null,
				writer_fault = writeFault, dropped_rows = complete ? (int?)dropped : null,
				matches_exposure_drained = primary, drained = primary && sealedProof,
				proof = sealedProof ? "sealed" : proofWriter == null || (proofWriter.EndComplete && proofWriter.ProofRows == 0) ? "none" : "unsealed",
				proof_reason = proofReason, proof_settled = proofSettled,
				proof_failed = proofSettled ? (long?)pr.Failed : null, proof_refused = proofSettled ? (long?)pr.Refused : null,
				proof_file = sealedProof ? proofName : null, proof_offset = sealedProof ? (long?)proofRange.Offset : null,
				proof_bytes = sealedProof ? (long?)proofRange.Bytes : null, proof_rows = sealedProof ? (int?)proofRange.Rows : null,
				proof_sha256 = sealedProof ? proofRange.Hash : null,
				failed = settled ? (long?)(mr.Failed + er.Failed + (writeFault ? 1 : 0)) : null,
				dropped = settled && complete ? (long?)(mr.Refused + er.Refused + dropped) : null,
				matches_file = file, matches_offset = m.Offset, matches_bytes = m.Bytes, matches_rows = m.Rows, matches_sha256 = m.Hash,
				exposure_indices = emitted, no_producers = complete && exposure == null && dropped == 0,
				exposure_file = exposure == null ? null : expName, exposure_offset = e.Offset, exposure_bytes = e.Bytes,
				exposure_rows = e.Rows, exposure_sha256 = e.Hash
			};

			WriteRecord(root, "learn_end_" + uid + ".json", record);
		}
	}
}
