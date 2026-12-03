#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	internal sealed class CrawlRefineryWait
	{
		int field = -1;
		int since;

		internal (int Field, int Since) Snapshot => (field, field < 0 ? 0 : since);

		// Only call after CrawlLookaheadSave has validated the entire snapshot.
		internal void Restore(int reachedField, int reachedSince)
		{
			field = reachedField;
			since = reachedSince;
		}

		internal bool Observe(int reachedField, int tick, int limit)
		{
			if (field != reachedField)
			{
				field = reachedField;
				since = tick;
			}

			return field >= 0 && tick - since >= Math.Max(1, limit);
		}
	}

	// Index identity comes from the resource map's fixed grid, never its moving resource centroid
	// or the separate refinery-component model. This saves hints, not a reservation or an order.
	internal static class CrawlLookaheadSave
	{
		internal sealed record Field([property: JsonRequired] int Index, [property: JsonRequired] int X, [property: JsonRequired] int Y);
		internal sealed record Park([property: JsonRequired] Field Field, [property: JsonRequired] int Until);
		internal sealed record State([property: JsonRequired] int Version, [property: JsonRequired] int Tick,
			[property: JsonRequired] int Columns, [property: JsonRequired] int Rows, [property: JsonRequired] int Stride,
			[property: JsonRequired] int Limit, [property: JsonRequired] Field[] Itinerary, [property: JsonRequired] Park[] Parks,
			[property: JsonRequired] int WaitField, [property: JsonRequired] int WaitSince);

		// Bound decoding before allocating. An oversized snapshot is omitted rather than truncated.
		const int MaxTextLength = 1024 * 1024;

		internal static string Encode(State state)
		{
			if (state == null)
				return null;

			var text = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(state));
			return text.Length <= MaxTextLength ? text : null;
		}

		internal static State Decode(string text)
		{
			if (string.IsNullOrEmpty(text) || text.Length > MaxTextLength)
				return null;

			try
			{
				return JsonSerializer.Deserialize<State>(Convert.FromBase64String(text));
			}
			catch (FormatException) { return null; }
			catch (JsonException) { return null; }
		}

		internal static State Capture(int tick, int columns, int rows, int stride, int limit,
			IReadOnlyList<int> itinerary, IReadOnlyDictionary<int, int> parks, (int Field, int Since) wait,
			Func<int, CPos?> gridCenter)
		{
			Field Witness(int i) => i >= 0 && (long)i < (long)columns * rows && gridCenter(i) is CPos c
				? new Field(i, c.X, c.Y) : null;

			var state = new State(1, tick, columns, rows, stride, Math.Max(1, limit),
				itinerary.Select(Witness).ToArray(),
				parks.Where(p => p.Value > tick).OrderBy(p => p.Key).Select(p => new Park(Witness(p.Key), p.Value)).ToArray(),
				wait.Field, wait.Since);
			return TryRestore(state, tick, columns, rows, stride, limit, gridCenter, out _, out _) ? state : null;
		}

		// Validate into temporary collections. No live planner state is touched on any rejection.
		internal static bool TryRestore(State state, int now, int columns, int rows, int stride, int limit,
			Func<int, CPos?> gridCenter, out int[] itinerary, out Dictionary<int, int> parks)
		{
			itinerary = null;
			parks = null;
			var count = (long)columns * rows;
			if (state == null || state.Version != 1 || now < 0 || state.Tick < 0 || state.Tick > now
				|| columns <= 0 || rows <= 0 || stride <= 0 || count > int.MaxValue
				|| state.Columns != columns || state.Rows != rows || state.Stride != stride || state.Limit != Math.Max(1, limit)
				|| state.Itinerary == null || state.Parks == null || state.Itinerary.Length > 3 || state.Parks.Length > count)
				return false;

			var seen = new HashSet<int>();
			bool Valid(Field f) => f != null && f.Index >= 0 && f.Index < count && seen.Add(f.Index)
				&& gridCenter(f.Index) is CPos c && c.X == f.X && c.Y == f.Y;

			foreach (var f in state.Itinerary)
				if (!Valid(f))
					return false;

			if (state.WaitField < -1 || state.WaitSince < 0 || state.WaitSince > state.Tick
				|| (state.WaitField == -1 ? state.WaitSince != 0 : state.Itinerary.Length == 0 || state.Itinerary[0].Index != state.WaitField))
				return false;

			var active = new Dictionary<int, int>();
			foreach (var p in state.Parks)
			{
				if (p == null || !Valid(p.Field) || p.Until <= state.Tick || (long)p.Until - state.Tick > state.Limit)
					return false;

				if (p.Until > now)
					active.Add(p.Field.Index, p.Until);
			}

			itinerary = state.Itinerary.Select(f => f.Index).ToArray();
			parks = active;
			return true;
		}
	}

	internal static class CrawlFieldLookahead
	{
		const int CandidateLimit = 8;
		const int Horizon = 3;

		internal static bool Eligible(int hops, bool inShortRange, bool reservedByMcv) =>
			!reservedByMcv && (hops <= 0 || inShortRange);

		internal static int ShortRange(int cap, int reach, int step, int mcvMinHops) =>
			(int)Math.Min(Math.Max(0, cap), Math.Max(0, reach) + (long)Math.Max(0, step) * Math.Max(0, (long)mcvMinHops - 1));

		// Keep every still-eligible waypoint in order. A zero-hop head stays at the
		// front until the caller's field census removes it as served or invalid.
		internal static ExpansionPlannerBotModule.FieldScore[] Replan(
			IReadOnlyList<ExpansionPlannerBotModule.FieldScore> candidates, IReadOnlyList<int> previous, int reach, int step)
		{
			var shortlist = new List<ExpansionPlannerBotModule.FieldScore>(CandidateLimit);
			foreach (var id in previous)
			{
				foreach (var field in candidates)
					if (field.Index == id)
					{
						shortlist.Add(field);
						break;
					}

				if (shortlist.Count == Horizon)
					return shortlist.ToArray();
			}

			var retained = shortlist.Count;
			foreach (var field in candidates)
			{
				if (!shortlist.Exists(f => f.Index == field.Index))
					shortlist.Add(field);
				if (shortlist.Count == CandidateLimit)
					break;
			}

			var count = shortlist.Count;
			if (count == 0)
				return Array.Empty<ExpansionPlannerBotModule.FieldScore>();

			var horizon = Math.Min(count, Horizon);
			var plan = new int[horizon];
			var best = new ExpansionPlannerBotModule.FieldScore[horizon];
			var legs = new int[count, count];
			for (var i = 0; i < count; i++)
				for (var j = 0; j < count; j++)
					legs[i, j] = ExpansionPlannerBotModule.Hops((shortlist[i].Center - shortlist[j].Center).Length, reach, step);

			var bestValue = double.NegativeInfinity;
			Search(0, 0, 0, 0);
			return best;

			void Search(int depth, int selected, long elapsed, double value)
			{
				if (depth == horizon)
				{
					if (value > bestValue)
					{
						for (var i = 0; i < horizon; i++)
							best[i] = shortlist[plan[i]];
						bestValue = value;
					}

					return;
				}

				var first = depth < retained ? depth : retained;
				var end = depth < retained ? depth + 1 : count;
				for (var i = first; i < end; i++)
				{
					var bit = 1 << i;
					if ((selected & bit) != 0)
						continue;

					var links = shortlist[i].Hops;
					for (var j = 0; j < depth; j++)
						links = Math.Min(links, legs[plan[j], i]);

					// Count a refinery as one step; don't make an in-reach refinery free.
					var finish = elapsed + links + 1;
					plan[depth] = i;
					Search(depth + 1, selected | bit, finish, value + shortlist[i].Score / finish);
				}
			}
		}
	}
}
