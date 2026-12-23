// SPDX-License-Identifier: GPL-3.0-or-later
#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	internal sealed record LearnGenerationDev(LearnLoadResult Result, string Id, string Bundle, byte[] Sidecar)
	{
		const string Schema = "learn-all-v2";
		internal const string SaveKey = "CameoLearnGenerationV1";
		internal string Pin => Id == null ? "shipped" : string.Join(".", Id, Result.PolicyHash, Result.SnapshotSha256, Bundle);

		static readonly string[] States =
		[
			"learn_council_state.yaml", "learn_council_r_state.yaml", "learn_council_bc_state.yaml", "learn_council_stamp.json"
		];

		internal static bool Digest(string s) => s?.Length == 64 && s.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
		static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

		static void Require(bool ok, string why)
		{
			if (!ok)
				throw new InvalidDataException(why);
		}

		static void Keys(JsonElement value, params string[] keys)
		{
			var allowed = new HashSet<string>(keys, StringComparer.Ordinal);
			foreach (var pair in value.EnumerateObject())
				Require(allowed.Remove(pair.Name), "duplicate_or_unknown_key");
			Require(allowed.Count == 0, "missing_key");
		}

		static void Plain(string path) => Require((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0, "redirect");

		static byte[] Read(string path, int max)
		{
			Plain(path);
			using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
			Require(file.Length > 0 && file.Length <= max, "size");
			var bytes = new byte[(int)file.Length];
			file.ReadExactly(bytes);
			return bytes;
		}

		internal static LearnGenerationDev ReadGeneration(string root, string pin)
		{
			Plain(root);
			using var enabled = JsonDocument.Parse(Read(Path.Combine(root, "enabled.json"), 1024));
			Keys(enabled.RootElement, "version", "enabled");
			Require(enabled.RootElement.GetProperty("version").GetInt32() == 1 && enabled.RootElement.GetProperty("enabled").GetBoolean(), "disabled");
			string id, policy, snapshot, bundle;
			if (pin == null)
			{
				using var pointer = JsonDocument.Parse(Read(Path.Combine(root, "current.json"), 4096));
				var p = pointer.RootElement;
				Keys(p, "version", "schema", "generation_id", "policy_hash", "snapshot_sha256", "bundle_sha256");
				Require(p.GetProperty("version").GetInt32() == 1 && p.GetProperty("schema").GetString() == Schema, "schema");
				id = p.GetProperty("generation_id").GetString();
				policy = p.GetProperty("policy_hash").GetString();
				snapshot = p.GetProperty("snapshot_sha256").GetString();
				bundle = p.GetProperty("bundle_sha256").GetString();
			}
			else
			{
				var parts = pin.Split('.');
				Require(parts.Length == 4, "save_pin");
				(id, policy, snapshot, bundle) = (parts[0], parts[1], parts[2], parts[3]);
			}

			Require(Digest(policy) && Digest(snapshot) && Digest(bundle) && id?.Length == 73 && id[8] == '_'
				&& id.Take(8).All(char.IsAsciiDigit) && id.Substring(9) == policy, "identity");
			var parent = Path.Combine(root, "generations");
			Plain(parent);
			var dir = Path.Combine(parent, id);
			Plain(dir);
			var raw = Read(Path.Combine(dir, "learn_all.yaml"), 64 << 20);
			Require(Hash(raw) == snapshot, "snapshot_hash");
			var result = LearnAllLoader.Load(() => "learn_all.yaml", _ => true, _ => new MemoryStream(raw, false), "generation");
			Require(result.Status == "loaded" && result.PolicyHash == policy && result.SnapshotSha256 == snapshot, "snapshot_parse");

			var manifest = Read(Path.Combine(dir, "bundle.json"), 8192);
			Require(Hash(manifest) == bundle, "bundle_hash");
			using var doc = JsonDocument.Parse(manifest);
			Keys(doc.RootElement, "version", "files");
			Require(doc.RootElement.GetProperty("version").GetInt32() == 1, "bundle_version");
			var files = doc.RootElement.GetProperty("files");
			var side = "learn_council_active_" + policy + ".json";
			var listed = files.TryGetProperty(side, out var export);
			Keys(files, listed ? States.Append(side).ToArray() : States);
			var absent = files.GetProperty(States[0]).ValueKind == JsonValueKind.Null;
			foreach (var name in States)
			{
				var path = Path.Combine(dir, name);
				var hash = files.GetProperty(name).GetString();
				if (absent)
					Require(hash == null && !File.Exists(path) && !Directory.Exists(path), "mixed_bundle");
				else
				{
					Plain(path);
					using var file = File.OpenRead(path);
					Require(file.Length > 0 && file.Length <= (128L << 20) && Digest(hash)
						&& Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant() == hash, "state_hash");
				}
			}

			var sidePath = Path.Combine(dir, side);
			Require(!absent || (!listed && !File.Exists(sidePath)), "side_without_state");
			byte[] sidecar = null;
			if (listed)
			{
				try
				{
					var bytes = Read(sidePath, 32 << 20);
					if (Hash(bytes) == export.GetString())
						sidecar = bytes;
				}
				catch (Exception)
				{
					// A remains valid. Never borrow the packaged B/C file for a local generation.
				}
			}

			return new(result, id, bundle, sidecar);
		}

		internal static LearnGenerationDev Select(string root, bool saved, string pin, Func<LearnLoadResult> shipped, out string why)
		{
			try
			{
				Require(!saved || !string.IsNullOrEmpty(pin), "save_pin_missing");
				Require(!saved || pin != "shipped", "save_shipped");
				var choice = ReadGeneration(root, saved ? pin : null);
				why = "verified";
				return choice;
			}
			catch (Exception e)
			{
				why = e is InvalidDataException ? e.Message : e.GetType().Name;
				return new(shipped(), null, null, null);
			}
		}

		internal static string Root => Path.Combine(Platform.SupportDir, "Cameo", "LearnEveryGame", Schema);
	}

	public partial class LearnAllBotModule
	{
		internal sealed class WorldChoice
		{
			public LearnGenerationDev Choice;
			public bool Restored;
			public readonly List<LearnAllBotModule> Seats = new();
		}

		static readonly ConditionalWeakTable<World, WorldChoice> Generations = new();
		LearnGenerationDev generation;
		string savedPin;
		public string GenerationId => generation?.Id;
		internal string SavePin => generation?.Pin;

		internal static void SupplyPin(Actor self, string pin)
		{
			var seat = self.TraitOrDefault<LearnAllBotModule>();
			if (seat != null)
				seat.savedPin = pin;
		}

		static bool Local(World w) => w.Type == WorldType.Regular && !w.IsReplay && !w.LobbyInfo.NonBotClients.Skip(1).Any();

		LearnLoadResult WorldTable(Func<LearnLoadResult> shipped)
		{
			if (Info.LearnedFile != "ai/learned/learn_all.yaml")
				return shipped();

			var state = Generations.GetOrCreateValue(world);
			state.Seats.Add(this);
			if (state.Choice == null)
			{
				var why = "network_or_replay";
				state.Choice = !Local(world) || world.IsLoadingGameSave ? new LearnGenerationDev(shipped(), null, null, null)
					: LearnGenerationDev.Select(LearnGenerationDev.Root, false, null, shipped, out why);
				if (!world.IsLoadingGameSave)
					GenerationRow(state.Choice, false, why);
			}

			generation = state.Choice;
			return generation.Result;
		}

		static void GenerationRow(LearnGenerationDev g, bool saved, string why) =>
			Log.Write("debug", $"LEARN-GENERATION from_save={saved} generation_id={g.Id ?? "shipped"} policy_hash={g.Result.PolicyHash} snapshot_sha256={g.Result.SnapshotSha256} reason={why}");

		// World.Tick calls this after all save traits and before the resumed bot tick.
		public static void ResumeGeneration(World w)
		{
			if (!Generations.TryGetValue(w, out var state) || state.Restored)
				return;

			state.Restored = true;
			var pins = state.Seats.Where(s => s.player.IsBot && !s.IsTraitDisabled).Select(s => s.savedPin).Distinct().ToArray();
			var why = "network_or_replay";
			if (Local(w))
				state.Choice = LearnGenerationDev.Select(LearnGenerationDev.Root, true, pins.Length == 1 ? pins[0] : null, () => state.Choice.Result, out why);

			GenerationRow(state.Choice, true, why);
			CouncilLoads.Remove(w);
			foreach (var seat in state.Seats)
			{
				seat.generation = state.Choice;
				seat.table = state.Choice.Result.Table;
				seat.PolicyHash = state.Choice.Result.PolicyHash;
				seat.SnapshotSha256 = state.Choice.Result.SnapshotSha256;
				seat.LoadStatus = state.Choice.Result.Status;
				seat.council = null;
				if (seat.Info.LearnCouncilActive && seat.player.IsBot && !seat.IsTraitDisabled)
					seat.BindCouncil(w);
			}
		}
	}
}
#endif
