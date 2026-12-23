// SPDX-License-Identifier: GPL-3.0-or-later
#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using OpenRA.Graphics;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;
using Clock = System.Diagnostics.Stopwatch;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	internal sealed class CouncilBudget
	{
		int computedAt = -1;
		int window, changes, suppressed;

		public bool Take(int tick)
		{
			if (computedAt == tick)
				return false;

			computedAt = tick;
			return true;
		}

		public bool LogRead(int tick, bool first, out int skipped)
		{
			skipped = 0;
			if (window != tick / 250)
			{
				window = tick / 250;
				changes = 0;
			}

			if (!first && changes >= 8)
			{
				suppressed++;
				return false;
			}

			if (!first)
				changes++;
			skipped = suppressed;
			suppressed = 0;
			return true;
		}
	}

	public partial class LearnAllBotModule : IWorldLoaded
	{
		// Share parsed and bound tables across seats with identical map measurements.
		// Weak world keys, no actor references in the value, no cache across games.
		static readonly ConditionalWeakTable<World, Dictionary<string, CouncilExport>> CouncilLoads = new();
		CouncilExport council;
		CouncilBudget councilBudget;
		Dictionary<string, int?> lastCouncil;
		Dictionary<(string Table, string Knob, CouncilQuery Query), CouncilAnswer> predictions;
		Dictionary<(string Own, string Main, string Style), CouncilQuery> queries;
		string[] queryEnemies;

		readonly record struct CouncilAnswer(int? B, string BReason, int? C, string CReason);

		void IWorldLoaded.WorldLoaded(World w, WorldRenderer renderer)
		{
			if (!Info.LearnCouncilActive || !player.IsBot)
				return;

			// The provider above us in ai.yaml queues its map build first.
			w.AddFrameEndTask(_ =>
			{
				if (!IsTraitDisabled && !w.IsLoadingGameSave)
					BindCouncil(w);
			});
		}

		void BindCouncil(World w)
		{
			var started = Clock.GetTimestamp();
			var map = MapScopeShadowDev.VectorOf(player.PlayerActor);
			var key = new StringBuilder(PolicyHash);
			if (map != null && map.Kind == ContextFeatureKind.Map)
				foreach (var field in ContextFeatureVector.SchemaFields(ContextFeatureKind.Map))
					key.Append('|').Append(map.Fields.TryGetValue(field, out var m) && m.Present ? m.Value.ToString(CultureInfo.InvariantCulture) : "?");

			var cache = CouncilLoads.GetOrCreateValue(w);
			var identity = key.ToString();
			if (!cache.TryGetValue(identity, out council))
			{
				cache.Add(identity, council = LoadCouncil(map));
				Log.Write("debug", $"COUNCIL-LOAD status={council.Status} policy={PolicyHash} export={council.Digest} source_kind={council.Source} phi={(council.Phi == null ? "absent" : council.Phi.Length == 0 ? "none" : "bound")} entries={council.Entries.Count} us={Clock.GetElapsedTime(started).Ticks / 10}");
			}

			councilBudget = new CouncilBudget();
			lastCouncil = new(StringComparer.Ordinal);
			predictions = new();
			queries = new();
		}

		CouncilExport LoadCouncil(ContextFeatureVector map)
		{
			if (LoadStatus != "loaded" || PolicyHash.Length != 64)
				return new CouncilExport("snapshot_missing");

			try
			{
				if (generation?.Id != null)
					return generation.Sidecar == null ? new CouncilExport("sidecar_missing_or_invalid")
						: CouncilExport.Parse(generation.Sidecar, PolicyHash, map);

				var fs = Game.ModData.DefaultFileSystem;
				var path = LearnedFilePath.Resolve($"ai/learned/learn_council_active_{PolicyHash}.json");
				if (!fs.Exists(path))
					return new CouncilExport("missing");

				using var stream = fs.Open(path);
				if (stream.Length is <= 0 or > 33554432)
					return new CouncilExport("size");
				var data = new byte[(int)stream.Length];
				stream.ReadExactly(data);
				return CouncilExport.Parse(data, PolicyHash, map);
			}
			catch (InvalidDataException e)
			{
				return new CouncilExport(e.Message);
			}
			catch (Exception)
			{
				return new CouncilExport("invalid_export");
			}
		}

		CouncilQuery Query(string main, string style)
		{
			if (queryEnemies != enemies)
			{
				if (queryEnemies != null && !queryEnemies.SequenceEqual(enemies))
				{
					queries.Clear();
					predictions.Clear();
				}

				queryEnemies = enemies;
			}

			var key = (ownFaction, main, style);
			if (queries.TryGetValue(key, out var query))
				return query;

			var weights = new Dictionary<string, int>(StringComparer.Ordinal);
			foreach (var enemy in enemies)
				if (!string.IsNullOrEmpty(enemy))
					weights[enemy] = weights.GetValueOrDefault(enemy) + 1;

			query = new CouncilQuery(string.IsNullOrEmpty(ownFaction) ? null : ownFaction, string.IsNullOrEmpty(style) ? null : style,
				council.Phi, weights, enemies.Length, string.IsNullOrEmpty(main) ? null : main);
			queries.Add(key, query);
			return query;
		}

		CouncilAnswer Predict(string name, string knob, string main, string style)
		{
			if (council.Status != "loaded")
				return new(null, council.Status, null, council.Status);
			var query = Query(main, style);
			if (!council.Entries.TryGetValue((name, knob), out var entry))
				return new(null, "no_rows", null, query.Known ? "support" : "unknown_context");
			var key = (name, knob, query);
			if (predictions.TryGetValue(key, out var answer))
				return answer;

			if (!councilBudget.Take(world.WorldTick))
				return new(null, "deferred", null, "deferred");

			var why = entry.Reason ?? (query.Phi == null ? "no_phi" : null);
			int? b = why == null ? LearnCouncilB.Value(entry.Terms, query) : null;
			var c = CouncilKernel.Value(entry.Slots, query, out var reason);
			answer = new CouncilAnswer(b, why, c, reason);
			predictions.Add(key, answer);
			return answer;
		}

		static string Display(int? value, string reason) => value?.ToString(CultureInfo.InvariantCulture) ?? reason;

		void ReadCouncil(string personality, string knob, string main, string style, bool held, ref int value)
		{
			if (council == null)
				return;

			var start = Clock.GetTimestamp();
			var name = held && personality != null && table.Personalities.TryGetValue(personality, out var own) && own.ContainsKey(knob)
				? personality : LearnTable.AnyPersonality;
			var result = held ? Predict(name, knob, main, style) : new CouncilAnswer(null, "no_a", null, "no_a");
			int? a = held ? value : null;
			if (held)
				value = CouncilKernel.Blend(value, result.B, result.C);

			int? used = held ? value : null;
			var first = !lastCouncil.TryGetValue(knob, out var previous);
			if (!first && previous == used)
				return;

			lastCouncil[knob] = used;
			if (!councilBudget.LogRead(world.WorldTick, first, out var skipped))
				return;

			Log.Write("debug", $"COUNCIL-ACTIVE seat={player.InternalName} suppressed={skipped} tick={world.WorldTick} table={name} knob={knob} policy={PolicyHash} export={council.Digest} source_kind={council.Source}" +
				$" a={Display(a, "not_in_snapshot")} b={Display(result.B, result.BReason)} c={Display(result.C, result.CReason)}" +
				$" kappa=20000 kappa_source=prior_max weights=334/333/333 weights_source=fixed_orch_1223 authority=1000 used={Display(used, "prior")} us={Clock.GetElapsedTime(start).Ticks / 10}");
		}
	}
}
#endif
