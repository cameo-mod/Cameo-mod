// SPDX-License-Identifier: GPL-3.0-or-later
#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenRA.Mods.CA.Traits.BotModules;
using Sample = OpenRA.Mods.Cameo.Traits.BotModules.CouncilKernel.Sample;
using Term = OpenRA.Mods.Cameo.Traits.BotModules.LearnCouncilB.Term;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	internal sealed class CouncilExport
	{
		internal sealed record Entry(string Reason, Term[] Terms, Sample[][] Slots);
		public readonly Dictionary<(string Table, string Knob), Entry> Entries = new();
		public readonly int[] Phi;
		public readonly string Status;
		public readonly string Digest, Source;

		public CouncilExport(string status, int[] phi = null, string digest = "", string source = "none")
		{
			Status = status;
			Phi = phi;
			Digest = digest;
			Source = source;
		}

		static void Require(bool ok, string error = "invalid_export")
		{
			if (!ok)
				throw new InvalidDataException(error);
		}

		static void Shape(JsonElement node, params string[] keys)
		{
			var seen = 0;
			foreach (var pair in node.EnumerateObject())
			{
				var index = Array.IndexOf(keys, pair.Name);
				Require(index >= 0 && (seen & (1 << index)) == 0);
				seen |= 1 << index;
			}

			Require(seen == (1 << keys.Length) - 1);
		}

		static string Name(JsonElement e, bool optional = false)
		{
			if (optional && e.ValueKind == JsonValueKind.Null)
				return null;
			var s = e.GetString();
			Require(!string.IsNullOrEmpty(s) && s.Length <= 256 && !s.Any(char.IsControl));
			return s;
		}

		static JsonElement.ArrayEnumerator Items(JsonElement e, int min, int max)
		{
			Require(e.GetArrayLength() >= min && e.GetArrayLength() <= max);
			return e.EnumerateArray();
		}

		static int[] Map(JsonElement contract, ContextFeatureVector map, out int dimensions)
		{
			Shape(contract, "version", "sha256", "features");
			var schema = ContextFeatureVector.SchemaFields(ContextFeatureKind.Map);
			var bytes = Encoding.UTF8.GetBytes("cameo-map-features|v2|" + string.Join("|", schema));
			var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
			Require(contract.GetProperty("version").GetInt32() == 2 && contract.GetProperty("sha256").GetString() == hash, "contract_mismatch");
			var fields = contract.GetProperty("features");
			var items = Items(fields, 0, 8);
			dimensions = fields.GetArrayLength();
			var result = new int[dimensions];
			var seen = new HashSet<int>();
			var present = false;
			var j = 0;
			foreach (var f in items)
			{
				Shape(f, "index", "name", "center", "spread");
				var index = f.GetProperty("index").GetInt32();
				var name = Name(f.GetProperty("name"));
				var center = f.GetProperty("center").GetInt32();
				var spread = f.GetProperty("spread").GetInt32();
				Require(index >= 0 && index < schema.Count && schema[index] == name && seen.Add(index) && spread > 0, "contract_mismatch");
				if (map != null && map.Kind == ContextFeatureKind.Map && map.Fields.TryGetValue(name, out var m) && m.Present)
				{
					present = true;
					result[j] = (int)Math.Clamp(LearnCouncilKit.RoundHalfAway(((long)m.Value - center) * 1000, spread), -3000, 3000);
				}

				j++;
			}

			return present || dimensions == 0 ? result : null;
		}

		static Term[] Columns(JsonElement b, int dimensions, out string reason)
		{
			var games = b.GetProperty("games").GetInt64();
			reason = Name(b.GetProperty("reason"), true);
			Require(games >= 0 && (games == 0 ? reason == "no_rows" : games < 20 ? reason == "min_games" : reason is null or "singular"));
			if (reason != null)
			{
				Shape(b, "games", "reason");
				return null;
			}

			Shape(b, "games", "reason", "coefficients");
			var terms = new List<Term>();
			var seen = new HashSet<(string, string, string)>();
			var counts = new Dictionary<string, int>();
			foreach (var item in Items(b.GetProperty("coefficients"), 1, 121))
			{
				Shape(item, "column", "beta_micro");
				var col = item.GetProperty("column");
				var kind = Name(col[0]);
				var count = counts.GetValueOrDefault(kind) + 1;
				counts[kind] = count;
				Require(count <= (kind switch { "1" => 1, "own" or "enemy" or "style" => 16, "phi" => dimensions, "pair" => 64, _ => 0 }));
				Require(col.GetArrayLength() == (kind == "1" ? 1 : kind == "pair" ? 3 : 2));
				var first = kind == "1" ? null : Name(col[1]);
				var second = kind == "pair" ? Name(col[2]) : null;
				var index = 0;
				if (kind == "phi")
				{
					Require(first.Length == 2 && first[0] == '0' && first[1] >= '0' && first[1] < '0' + dimensions);
					index = first[1] - '0';
				}

				var beta = item.GetProperty("beta_micro").GetInt64();
				Require(beta is >= -1000000000000L and <= 1000000000000L && seen.Add((kind, first, second)));
				terms.Add(new Term(kind, first, second, index, beta));
			}

			Require(counts.ContainsKey("1"));
			return terms.ToArray();
		}

		static Sample ReadSample(JsonElement row, int[] query, int dimensions)
		{
			Shape(row, "own", "main", "style", "total", "enemies", "phi", "label");
			var total = row.GetProperty("total").GetInt32();
			var label = row.GetProperty("label").GetInt32();
			Require(total is >= 0 and <= 1000000 && label is >= 50 and <= 20000);
			var remaining = total;
			var weights = new Dictionary<string, int>(StringComparer.Ordinal);
			foreach (var pair in Items(row.GetProperty("enemies"), 0, 64))
			{
				Require(pair.GetArrayLength() == 2);
				var weight = pair[1].GetInt32();
				Require(weight > 0 && weight <= remaining);
				weights.Add(Name(pair[0]), weight);
				remaining -= weight;
			}

			var distance = 0;
			var i = 0;
			foreach (var p in Items(row.GetProperty("phi"), dimensions, dimensions))
			{
				var value = p.GetInt32();
				Require(value is >= -3000 and <= 3000);
				if (query != null)
					distance += Math.Abs(query[i] - value);
				i++;
			}

			// Only the distance survives binding. Empty phi marks a valid row, including d=0.
			var context = new CouncilQuery(Name(row.GetProperty("own"), true), Name(row.GetProperty("style"), true),
				Array.Empty<int>(), weights, total, Name(row.GetProperty("main"), true));
			return new Sample(context, label, distance);
		}

		internal static CouncilExport Parse(byte[] data, string policy, ContextFeatureVector map)
		{
			using var json = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 16 });
			var root = json.RootElement;
			Shape(root, "source_kind", "format", "version", "policy_hash", "feature_contract", "kappa", "weights", "c_params", "entries");
			Require(root.GetProperty("format").GetString() == "learn_council_active" && root.GetProperty("version").GetInt32() == 1);
			Require(policy.Length == 64 && root.GetProperty("policy_hash").GetString() == policy, "snapshot_mismatch");
			var k = root.GetProperty("kappa");
			var w = root.GetProperty("weights");
			var p = root.GetProperty("c_params");
			Shape(k, "value", "source");
			Shape(w, "a", "b", "c", "source");
			Shape(p, "tau", "h", "delta_f", "delta_s", "delta_e");
			Require(k.GetProperty("value").GetInt32() == 20000 && k.GetProperty("source").GetString() == "prior_max"
				&& w.GetProperty("a").GetInt32() == 334 && w.GetProperty("b").GetInt32() == 333 && w.GetProperty("c").GetInt32() == 333
				&& w.GetProperty("source").GetString() == "fixed_orch_1223" && p.GetProperty("tau").GetInt32() == 2000
				&& p.GetProperty("h").GetInt32() == LearnCouncilC.HPrior && p.GetProperty("delta_f").GetInt32() == LearnCouncilC.DeltaFPrior
				&& p.GetProperty("delta_s").GetInt32() == LearnCouncilC.DeltaSPrior && p.GetProperty("delta_e").GetInt32() == LearnCouncilC.DeltaEPrior, "calibration_mismatch");
			var phi = Map(root.GetProperty("feature_contract"), map, out var dimensions);
			var source = Name(root.GetProperty("source_kind"));
			Require(source is "preview" or "campaign");
			var export = new CouncilExport("loaded", phi, Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(), source);
			foreach (var e in Items(root.GetProperty("entries"), 0, 4096))
			{
				Shape(e, "table", "knob", "b", "c");
				var terms = Columns(e.GetProperty("b"), dimensions, out var reason);
				var c = e.GetProperty("c");
				Shape(c, "slots");
				var slots = new List<Sample[]>();
				long previous = -1;
				foreach (var slot in Items(c.GetProperty("slots"), 0, 64))
				{
					Shape(slot, "seq", "rows");
					var seq = slot.GetProperty("seq").GetInt64();
					Require(seq > previous);
					previous = seq;
					var rows = new List<Sample>();
					foreach (var r in Items(slot.GetProperty("rows"), 1, 64))
						rows.Add(ReadSample(r, phi, dimensions));
					slots.Add(rows.ToArray());
				}

				export.Entries.Add((Name(e.GetProperty("table")), Name(e.GetProperty("knob"))), new Entry(reason, terms, slots.ToArray()));
			}

			return export;
		}
	}
}
#endif
