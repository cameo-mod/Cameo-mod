// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>Counts whole searches; a plain caller records a search without applying a cap.</summary>
	public class RouteSearchBudget
	{
		int tick = -1;
		int used;

		public int Used(int now) => tick == now ? used : 0;
		public bool Left(int now, int cap) => Used(now) < Math.Max(0, cap);

		void StartTick(int now)
		{
			if (tick == now)
				return;

			tick = now;
			used = 0;
		}

		public void Count(int now)
		{
			StartTick(now);
			used++;
		}

		public bool Take(int now, int cap)
		{
			StartTick(now);
			if (!Left(now, cap))
				return false;

			used++;
			return true;
		}
	}

	public sealed class SafeRouteCA
	{
		static readonly ConditionalWeakTable<Player, SafeRouteCA> Services = new();
		static readonly IReadOnlyList<CPos> NoPath = Array.Empty<CPos>();

		public enum Status
		{
			Found,
			NoPath,
			Deferred,
			Overrun,
			FromMemo,
		}

		/// <summary>
		/// The caller binds its existing mover, source, goal, blocker and cost arguments in Search.
		/// A nonzero memo key must identify all those inputs for this caller in the current tick.
		/// KnownOverrun: the caller has proved that the search would pass CellLimit, so it is not run and every follow-up of an overrun stays the same.
		/// FirstCost receives each distinct cell once, with the cost the search was given for it (needs CellLimit or CountDistinct).
		/// </summary>
		public readonly record struct Request(int Tick, string CallerId, ulong MemoKey, int? CallerCap, int CellLimit,
			Func<CPos, int> Cost, Func<Func<CPos, int>, List<CPos>> Search, bool GoalFirst = true, int OverrunHoldTicks = 0,
			string MemoOwner = null, ulong OverrunKey = 0, CPos? NormalizeFrom = null, bool CountDistinct = false,
			bool KnownOverrun = false, Action<CPos, int> FirstCost = null);

		public readonly record struct Result(Status Status, IReadOnlyList<CPos> Path, int Cells);

		readonly RouteSearchBudget budget = new();
		readonly Dictionary<string, int> callerSearches = new(StringComparer.Ordinal);
		readonly Dictionary<string, int> callerCaps = new(StringComparer.Ordinal);
		readonly Dictionary<(string Caller, ulong Key), IReadOnlyList<CPos>> memo = [];
		readonly Dictionary<(string Caller, ulong Key), long> overrunUntil = [];
		readonly List<(string Caller, ulong Key)> expiredOverruns = [];
		readonly Player player;
		int currentTick = int.MinValue;

#if CAMEO_DEV_LOGGING
		readonly Dictionary<string, (long Calls, long Total, long Max, long Slow)> observations = new(StringComparer.Ordinal);
		int observedWindow = -1;
		int slowWindow = -1;
		int slowRows;
#endif

		public SafeRouteCA() { }

		SafeRouteCA(Player player)
		{
			this.player = player;
		}

		public static SafeRouteCA For(Player player) => Services.GetValue(player, static owner => new SafeRouteCA(owner));

		public static void CountPlain(Player player) => For(player).CountPlain(player.World.WorldTick);

		public void CountPlain(int tick) => budget.Count(tick);

		public int Used(int tick) => budget.Used(tick);

		void StartTick(int tick)
		{
			if (currentTick == tick)
				return;

#if CAMEO_DEV_LOGGING
			using var smartSpan = OpenRA.Mods.CA.Traits.SmartCost.Span("route_prep");
#endif
			currentTick = tick;
			callerSearches.Clear();
			callerCaps.Clear();
			memo.Clear();
			foreach (var pair in overrunUntil)
				if (pair.Value <= currentTick)
					expiredOverruns.Add(pair.Key);

			foreach (var expired in expiredOverruns)
				overrunUntil.Remove(expired);

			expiredOverruns.Clear();
		}

		public int Used(int tick, string callerId) =>
			currentTick == tick && callerSearches.TryGetValue(callerId, out var used) ? used : 0;

		public bool Left(int tick, string callerId, int cap) => Used(tick, callerId) < Math.Max(0, cap);

		public bool TakeCallerSlot(int tick, string callerId, Func<int> resolveCap, int minimumCap, out int cap)
		{
			StartTick(tick);
			if (!callerCaps.TryGetValue(callerId, out cap))
				callerCaps[callerId] = cap = resolveCap();

			if (!Left(tick, callerId, Math.Max(minimumCap, cap)))
				return false;

			callerSearches[callerId] = Used(tick, callerId) + 1;
			return true;
		}

		public bool TryMemo(int tick, string callerId, ulong key, out IReadOnlyList<CPos> path)
		{
			StartTick(tick);
			path = null;
			return key != 0 && memo.TryGetValue((callerId, key), out path);
		}

		public bool OverrunHeld(int tick, string callerId, ulong key)
		{
			StartTick(tick);
			return key != 0 && overrunUntil.ContainsKey((callerId, key));
		}

		/// <summary>Runs a whole search using the service's standard memo and admission order.</summary>
		public Result Find(in Request request)
		{
			var memoOwner = request.MemoOwner ?? request.CallerId;
			if (TryMemo(request.Tick, memoOwner, request.MemoKey, out var saved))
				return new Result(Status.FromMemo, saved, 0);

			var overrunKey = request.OverrunKey == 0 ? request.MemoKey : request.OverrunKey;
			if (request.OverrunHoldTicks > 0 && OverrunHeld(request.Tick, memoOwner, overrunKey))
				return new Result(Status.Overrun, NoPath, 0);

			if (request.CallerCap is int cap && !Left(request.Tick, request.CallerId, cap))
				return new Result(Status.Deferred, NoPath, 0);

			callerSearches[request.CallerId] = Used(request.Tick, request.CallerId) + 1;
			return RunSearch(request);
		}

		/// <summary>Executes an actual search after a caller's ordered admission and cheap exits.</summary>
		public Result RunSearch(in Request request)
		{
#if CAMEO_DEV_LOGGING
			using var smartSpan = OpenRA.Mods.CA.Traits.SmartCost.Span("route_search");
#endif
			StartTick(request.Tick);
			budget.Count(request.Tick);
#if CAMEO_DEV_LOGGING
			var start = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			var result = Search(request);
			var memoOwner = request.MemoOwner ?? request.CallerId;
			if (request.MemoKey != 0 && result.Status == Status.Found)
				memo[(memoOwner, request.MemoKey)] = result.Path;
			else if (result.Status == Status.Overrun && request.OverrunHoldTicks > 0)
			{
				var overrunKey = request.OverrunKey == 0 ? request.MemoKey : request.OverrunKey;
				if (overrunKey != 0)
					overrunUntil[(memoOwner, overrunKey)] = (long)request.Tick + request.OverrunHoldTicks;
			}

#if CAMEO_DEV_LOGGING
			ReportSearch(request, result, start);
#endif
			return result;
		}

		public sealed class DeferSearch : Exception { }

		sealed class CellLimitExceeded : Exception { }

		static Result Search(in Request request)
		{
			if (request.KnownOverrun)
				return new Result(Status.Overrun, NoPath, request.CellLimit + 1);

			var seen = request.CellLimit > 0 || request.CountDistinct ? new HashSet<CPos>() : null;
			var evaluations = 0;
			var limit = request.CellLimit;
			var cost = request.Cost;
			var firstCost = request.FirstCost;
			List<CPos> path;
			try
			{
				path = request.Search(seen == null && cost == null ? null : cell =>
				{
					var first = seen == null || seen.Add(cell);
					if (first)
						evaluations++;
					if (limit > 0 && evaluations > limit)
						throw new CellLimitExceeded();

					var value = cost?.Invoke(cell) ?? 0;
					if (first)
						firstCost?.Invoke(cell, value);

					return value;
				});
			}
			catch (CellLimitExceeded)
			{
				return new Result(Status.Overrun, NoPath, evaluations);
			}
			catch (DeferSearch)
			{
				return new Result(Status.Deferred, NoPath, evaluations);
			}

			if (path == null || path.Count == 0)
				return new Result(Status.NoPath, NoPath, evaluations);

			var owned = path.ToArray();
			var reverse = request.NormalizeFrom is CPos from
				? (owned[0] - from).LengthSquared > (owned[^1] - from).LengthSquared
				: request.GoalFirst;
			if (reverse)
				Array.Reverse(owned);

			return new Result(Status.Found, Array.AsReadOnly(owned), evaluations);
		}

#if CAMEO_DEV_LOGGING
		public readonly struct Observation : IDisposable
		{
			readonly Player player;
			readonly string callerId;
			readonly long start;

			public Observation(Player player, string callerId)
			{
				this.player = player;
				this.callerId = callerId;
				start = System.Diagnostics.Stopwatch.GetTimestamp();
			}

			public void Dispose() => RecordSince(player, callerId, start);
		}

		public static void RecordSince(Player player, string callerId, long start) =>
			RecordElapsed(player, callerId, System.Diagnostics.Stopwatch.GetTimestamp() - start);

		public static void RecordElapsed(Player player, string callerId, long elapsed)
		{
			if (CameoTelemetry.Enabled(player.World))
				For(player).Observe(player.World.WorldTick, callerId, elapsed);
		}

		void Observe(int tick, string callerId, long elapsed)
		{
			static double Us(long ticks) => ticks * 1000000.0 / System.Diagnostics.Stopwatch.Frequency;
			var window = tick / 250;
			if (observedWindow != window)
			{
				foreach (var pair in observations)
				{
					var v = pair.Value;
					Log.Write("debug", FormattableString.Invariant($"safe_route_observed player={player.InternalName} window={observedWindow} caller={pair.Key} searches={v.Calls} total_us={Us(v.Total):F1} max_us={Us(v.Max):F1} ge5={v.Slow}"));
				}

				observedWindow = window;
				observations.Clear();
			}

			observations.TryGetValue(callerId, out var current);
			observations[callerId] = (current.Calls + 1, current.Total + elapsed, Math.Max(current.Max, elapsed), current.Slow + (Us(elapsed) >= 5000 ? 1 : 0));
		}
#endif

#if CAMEO_DEV_LOGGING
		void ReportSearch(in Request request, Result result, long start)
		{
			if (player == null || !CameoTelemetry.Enabled(player.World))
				return;

			var ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
			if (ms < 5)
				return;

			var window = request.Tick / 250;
			if (slowWindow != window)
			{
				slowWindow = window;
				slowRows = 0;
			}

			if (slowRows++ < 16)
				Log.Write("debug", FormattableString.Invariant($"safe_route player={player.InternalName} tick={request.Tick} caller={request.CallerId} status={result.Status} cells={result.Cells} ms={ms:F3} searches={Used(request.Tick)}"));
		}
#endif
	}
}
