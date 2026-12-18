#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Text;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// HARASS-LANES S1+S2 (design pending/PLAYTEST_20261212_HARASS_LANES_WORKHORSE_01.md 47b71876, S0 be8f7576; row raid_lanes_pick): the pure rules of the
	/// single raid lane owner. Guerrilla, Harass, InfantryRush and TankSneak raids pick their lane here. Nothing in this class reads the world: every input is
	/// a number, a cell list the map publishes (terrain, bounds, public starts) or a value the seat itself observed (its remembered threat, its own and its
	/// allies' raid history). The world half (lane set build, caches, the ally board) is SquadManagerBotModuleCA.RaidLanes.cs.
	/// <para>
	/// The pick: score_i = th_len*len_i + th_edge*edge_i + th_exp*exposure_i + th_main*mainOverlap_i + th_rep*recency_i + th_ally*allyRecency_i;
	/// p_i = (1 - eps) * softmax(score / T)_i + eps / K; one draw from the module's own seeded per-bot stream (the caller passes it). All maths is fixed-order double maths and the draw
	/// is an integer weight walk, so the same inputs and the same draw give the same lane on every run.
	/// </para>
	/// </summary>
	public static class RaidLanes
	{
		/// <summary>Fixed safety clamps (design 2.3): the exploration floor never drops below 5 percent, so a learned policy can never collapse onto one lane.</summary>
		public const double ExploreFloorMin = 0.05;
		public const double ExploreFloorMax = 1.0;
		public const double TemperatureMin = 0.25;
		public const double TemperatureMax = 4.0;
		public const double ThetaAbsMax = 5.0;

		/// <summary>The integer weight scale of the pick walk (2^20): a lane at the floor of 5 percent over 6 lanes still holds about 8700 weight units.</summary>
		public const int WeightScale = 1 << 20;

		/// <summary>The generic, continuous lane features the pick sees (never a lane index or a map id).</summary>
		public readonly struct Features
		{
			/// <summary>Lane length over the shortest candidate's length (1 = the shortest).</summary>
			public readonly double Len;

			/// <summary>Fraction of the lane's cells within the edge margin of the map bounds (0..1).</summary>
			public readonly double Edge;

			/// <summary>Remembered threat along the lane over the largest candidate's (0..1; 0 = nothing remembered).</summary>
			public readonly double Exposure;

			/// <summary>Overlap with the route the own main army last used (0..1).</summary>
			public readonly double Main;

			/// <summary>Decayed count of own raids on this lane this game.</summary>
			public readonly double Recency;

			/// <summary>Decayed count of allied raids on this lane this game.</summary>
			public readonly double Ally;

			public Features(double len, double edge, double exposure, double main, double recency, double ally)
			{
				Len = len;
				Edge = edge;
				Exposure = exposure;
				Main = main;
				Recency = recency;
				Ally = ally;
			}
		}

		/// <summary>The priors of the pick (learnable at S3), already clamped by <see cref="Clamp"/> or <see cref="FromInfo"/>.</summary>
		public readonly struct Priors
		{
			public readonly double ThetaLen;
			public readonly double ThetaEdge;
			public readonly double ThetaExposure;
			public readonly double ThetaMain;
			public readonly double ThetaRepeat;
			public readonly double ThetaAlly;
			public readonly double Temperature;
			public readonly double ExploreFloor;

			Priors(double len, double edge, double exposure, double main, double repeat, double ally, double temperature, double exploreFloor)
			{
				ThetaLen = len;
				ThetaEdge = edge;
				ThetaExposure = exposure;
				ThetaMain = main;
				ThetaRepeat = repeat;
				ThetaAlly = ally;
				Temperature = temperature;
				ExploreFloor = exploreFloor;
			}

			/// <summary>The design 2.2 starting values: th_len -1.0, th_edge +0.5, th_exp -1.5, th_main -0.5, th_rep -1.0, th_ally -0.5, T 1.0, eps 0.10.</summary>
			public static Priors Default => Clamp(-1.0, 0.5, -1.5, -0.5, -1.0, -0.5, 1.0, 0.10);

			/// <summary>Every value clamped at read time: |theta| at most 5, T in [0.25, 4], eps in [0.05, 1]. A NaN reads as the clamp's lower bound.</summary>
			public static Priors Clamp(double len, double edge, double exposure, double main, double repeat, double ally, double temperature, double exploreFloor)
			{
				return new Priors(ClampTheta(len), ClampTheta(edge), ClampTheta(exposure), ClampTheta(main), ClampTheta(repeat), ClampTheta(ally),
					ClampRange(temperature, TemperatureMin, TemperatureMax), ClampRange(exploreFloor, ExploreFloorMin, ExploreFloorMax));
			}

			/// <summary>The yaml form: thetas and T in hundredths, eps in percent (ints are what the trait info loads); clamped as <see cref="Clamp"/>.</summary>
			public static Priors FromInfo(int lenX100, int edgeX100, int exposureX100, int mainX100, int repeatX100, int allyX100, int temperatureX100, int exploreFloorPct)
			{
				return Clamp(lenX100 / 100.0, edgeX100 / 100.0, exposureX100 / 100.0, mainX100 / 100.0, repeatX100 / 100.0, allyX100 / 100.0,
					temperatureX100 / 100.0, exploreFloorPct / 100.0);
			}
		}

		public static double ClampTheta(double theta) => ClampRange(theta, -ThetaAbsMax, ThetaAbsMax);

		public static double ClampRange(double value, double min, double max)
		{
			if (double.IsNaN(value) || value < min)
				return min;

			return value > max ? max : value;
		}

		/// <summary>The linear score of one lane.</summary>
		public static double Score(in Features f, in Priors p)
		{
			return p.ThetaLen * f.Len + p.ThetaEdge * f.Edge + p.ThetaExposure * f.Exposure + p.ThetaMain * f.Main
				+ p.ThetaRepeat * f.Recency + p.ThetaAlly * f.Ally;
		}

		/// <summary>
		/// The softmax-with-floor probabilities: p_i = (1 - eps) * softmax(score / T)_i + eps / K, in candidate order. Every p_i is at least eps / K.
		/// An empty list gives an empty array.
		/// </summary>
		public static double[] Probabilities(IReadOnlyList<Features> features, in Priors priors)
		{
			var k = features.Count;
			var p = new double[k];
			if (k == 0)
				return p;

			var t = ClampRange(priors.Temperature, TemperatureMin, TemperatureMax);
			var eps = ClampRange(priors.ExploreFloor, ExploreFloorMin, ExploreFloorMax);
			var max = double.NegativeInfinity;
			for (var i = 0; i < k; i++)
			{
				var s = Score(features[i], priors) / t;
				if (double.IsNaN(s))
					s = double.NegativeInfinity;

				p[i] = s;
				if (s > max)
					max = s;
			}

			var sum = 0.0;
			for (var i = 0; i < k; i++)
			{
				var e = double.IsNegativeInfinity(max) ? 1.0 : Math.Exp(p[i] - max);
				p[i] = e;
				sum += e;
			}

			var floor = eps / k;
			for (var i = 0; i < k; i++)
			{
				var soft = sum > 0 ? p[i] / sum : 1.0 / k;
				p[i] = (1.0 - eps) * soft + floor;
			}

			return p;
		}

		/// <summary>The integer weights of the pick walk: round(p_i * WeightScale), at least 1 each.</summary>
		public static int[] Weights(IReadOnlyList<double> probabilities)
		{
			var w = new int[probabilities.Count];
			for (var i = 0; i < w.Length; i++)
			{
				var p = probabilities[i];
				var v = double.IsNaN(p) || p <= 0 ? 0 : Math.Round(p * WeightScale);
				w[i] = (int)Math.Max(1, Math.Min(WeightScale, v));
			}

			return w;
		}

		/// <summary>
		/// The weighted pick with ONE draw: <paramref name="nextBelow"/>(total) must return an int in [0, total). Returns the candidate index, or -1 for an
		/// empty list (no draw is made then). A draw outside the range is clamped into it.
		/// </summary>
		public static int Pick(IReadOnlyList<double> probabilities, Func<int, int> nextBelow)
		{
			if (probabilities.Count == 0)
				return -1;

			var w = Weights(probabilities);
			long total = 0;
			foreach (var x in w)
				total += x;

			var draw = nextBelow((int)Math.Min(int.MaxValue, total));
			if (draw < 0)
				draw = 0;

			long cum = 0;
			for (var i = 0; i < w.Length; i++)
			{
				cum += w[i];
				if (draw < cum)
					return i;
			}

			return w.Length - 1;
		}

		/// <summary>Exponential recency decay: value * 0.5^(elapsed / halfLife). A half-life of 0 or less never decays; negative elapsed counts as 0.</summary>
		public static double Decay(double value, int elapsedTicks, int halfLifeTicks)
		{
			if (halfLifeTicks <= 0 || elapsedTicks <= 0)
				return value;

			return value * Math.Pow(0.5, (double)elapsedTicks / halfLifeTicks);
		}

		/// <summary>The length ratios of the candidates (length over the shortest positive length; 1 when no length is known).</summary>
		public static double[] LenRatios(IReadOnlyList<int> lengths)
		{
			var r = new double[lengths.Count];
			var min = int.MaxValue;
			foreach (var l in lengths)
				if (l > 0 && l < min)
					min = l;

			for (var i = 0; i < r.Length; i++)
				r[i] = min == int.MaxValue || lengths[i] <= 0 ? 1.0 : (double)lengths[i] / min;

			return r;
		}

		/// <summary>The exposure features: each sum over the largest (0..1); all 0 when nothing is remembered on any candidate. Negative sums count as 0.</summary>
		public static double[] NormalizeExposure(IReadOnlyList<long> sums)
		{
			var r = new double[sums.Count];
			long max = 0;
			foreach (var s in sums)
				if (s > max)
					max = s;

			if (max <= 0)
				return r;

			for (var i = 0; i < r.Length; i++)
				r[i] = sums[i] <= 0 ? 0.0 : (double)sums[i] / max;

			return r;
		}

		/// <summary>
		/// Every cell along the polyline through <paramref name="waypoints"/> (Chebyshev steps, rounded to the nearest cell), each join once, the last
		/// waypoint included. Integer maths only.
		/// </summary>
		public static List<(int X, int Y)> Densify(IReadOnlyList<(int X, int Y)> waypoints)
		{
			var cells = new List<(int X, int Y)>();
			if (waypoints.Count == 0)
				return cells;

			for (var i = 0; i + 1 < waypoints.Count; i++)
			{
				var a = waypoints[i];
				var b = waypoints[i + 1];
				var dx = b.X - a.X;
				var dy = b.Y - a.Y;
				var n = Math.Max(Math.Abs(dx), Math.Abs(dy));
				for (var k = 0; k < n; k++)
					cells.Add((a.X + RoundDiv(dx * k, n), a.Y + RoundDiv(dy * k, n)));
			}

			cells.Add(waypoints[waypoints.Count - 1]);
			return cells;
		}

		static int RoundDiv(int a, int n)
		{
			// Round half away from zero, symmetric for negative numerators (n > 0).
			return a >= 0 ? (2 * a + n) / (2 * n) : -((-2 * a + n) / (2 * n));
		}

		/// <summary>The lane length: the sum of the Chebyshev steps between consecutive waypoints.</summary>
		public static int PathLength(IReadOnlyList<(int X, int Y)> waypoints)
		{
			var len = 0;
			for (var i = 0; i + 1 < waypoints.Count; i++)
				len += Math.Max(Math.Abs(waypoints[i + 1].X - waypoints[i].X), Math.Abs(waypoints[i + 1].Y - waypoints[i].Y));

			return len;
		}

		/// <summary>
		/// The fraction of <paramref name="cells"/> within <paramref name="margin"/> cells of the map bounds (left/top inclusive, right/bottom exclusive, as
		/// Map.Bounds). 0 for an empty list.
		/// </summary>
		public static double EdgeFraction(IReadOnlyList<(int X, int Y)> cells, int left, int top, int right, int bottom, int margin)
		{
			if (cells.Count == 0)
				return 0;

			var m = Math.Max(0, margin);
			var near = 0;
			foreach (var c in cells)
				if (c.X - left < m || right - 1 - c.X < m || c.Y - top < m || bottom - 1 - c.Y < m)
					near++;

			return (double)near / cells.Count;
		}

		/// <summary>The sorted, distinct coarse buckets (bucketCells x bucketCells cells) the cells fall in: the node set the overlap is measured on.</summary>
		public static int[] Buckets(IReadOnlyList<(int X, int Y)> cells, int bucketCells)
		{
			var size = Math.Max(1, bucketCells);
			var set = new SortedSet<int>();
			foreach (var c in cells)
				set.Add(BucketKey(FloorDiv(c.X, size), FloorDiv(c.Y, size)));

			var result = new int[set.Count];
			set.CopyTo(result);
			return result;
		}

		static int FloorDiv(int a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);

		static int BucketKey(int bx, int by) => unchecked((bx << 16) ^ (by & 0xFFFF));

		/// <summary>
		/// The percentage of <paramref name="a"/>'s buckets that are also in <paramref name="b"/> (both sorted ascending, distinct); 0 when a is empty.
		/// Not symmetric: the denominator is a's size.
		/// </summary>
		public static int OverlapPct(int[] a, int[] b)
		{
			if (a == null || b == null || a.Length == 0 || b.Length == 0)
				return 0;

			var shared = 0;
			int i = 0, j = 0;
			while (i < a.Length && j < b.Length)
			{
				if (a[i] == b[j])
				{
					shared++;
					i++;
					j++;
				}
				else if (a[i] < b[j])
					i++;
				else
					j++;
			}

			return (int)((long)shared * 100 / a.Length);
		}

		/// <summary>
		/// The lane dedupe: candidates are taken in order; one is dropped when it is empty or when at least <paramref name="overlapMaxPct"/> percent of its
		/// buckets lie in a lane already kept. At most <paramref name="laneMax"/> lanes are kept (at least 1). Returns the kept candidate indices in order.
		/// </summary>
		public static List<int> Dedupe(IReadOnlyList<int[]> candidates, int overlapMaxPct, int laneMax)
		{
			var kept = new List<int>();
			var cap = Math.Max(1, laneMax);
			var limit = Math.Clamp(overlapMaxPct, 1, 100);
			for (var c = 0; c < candidates.Count && kept.Count < cap; c++)
			{
				var cand = candidates[c];
				if (cand == null || cand.Length == 0)
					continue;

				var duplicate = false;
				foreach (var k in kept)
				{
					if (OverlapPct(cand, candidates[k]) >= limit)
					{
						duplicate = true;
						break;
					}
				}

				if (!duplicate)
					kept.Add(c);
			}

			return kept;
		}

		/// <summary>The index of the waypoint nearest to a cell (squared distance, ties by the lower index) within [first, last]; -1 for an empty range.</summary>
		public static int NearestIndex(IReadOnlyList<(int X, int Y)> waypoints, int x, int y, int first, int last)
		{
			var best = -1;
			var bestD = long.MaxValue;
			var lo = Math.Max(0, first);
			var hi = Math.Min(waypoints.Count - 1, last);
			for (var i = lo; i <= hi; i++)
			{
				var dx = (long)(waypoints[i].X - x);
				var dy = (long)(waypoints[i].Y - y);
				var d = dx * dx + dy * dy;
				if (d < bestD)
				{
					bestD = d;
					best = i;
				}
			}

			return best;
		}

		/// <summary>
		/// The waypoint window a raid walks on a lane: from the waypoint nearest the squad's start (searched at or before the target's waypoint) to the
		/// waypoint nearest the target. Returns (start, end) indices; (-1, -1) for an empty lane. The walk itself uses the waypoints after start up to end.
		/// </summary>
		public static (int Start, int End) Window(IReadOnlyList<(int X, int Y)> waypoints, int fromX, int fromY, int toX, int toY)
		{
			if (waypoints.Count == 0)
				return (-1, -1);

			var end = NearestIndex(waypoints, toX, toY, 0, waypoints.Count - 1);
			var start = NearestIndex(waypoints, fromX, fromY, 0, end);
			return (start, end);
		}

		/// <summary>The probabilities as a compact DEV-log string: permille values joined by '/', for example "163/213/233/178/213". Culture-free.</summary>
		public static string CompactProbabilities(IReadOnlyList<double> probabilities)
		{
			var sb = new StringBuilder();
			for (var i = 0; i < probabilities.Count; i++)
			{
				if (i > 0)
					sb.Append('/');

				sb.Append(Milli(probabilities[i]));
			}

			return sb.ToString();
		}

		/// <summary>A value in thousandths, rounded (for the integer-only decision rows).</summary>
		public static int Milli(double value)
		{
			if (double.IsNaN(value))
				return 0;

			var v = Math.Round(value * 1000.0);
			return (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, v));
		}
	}
}
