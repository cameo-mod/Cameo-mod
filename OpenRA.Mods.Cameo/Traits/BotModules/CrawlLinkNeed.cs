#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// CRAWL-FRONT-01 F1 (row crawl_link_need; design CRAWL_FRONT_01_DESIGN_FABLE_02, USER 12-18 on barracks): which building the crawl buys as its next link.
	/// A legal link already READY or in production in a Building queue IS the next link (it is already paid for). Only when the queue holds none is a filler published,
	/// chosen by a SCORED rule, never by a name: crawl reach per cost (footprint cells per credit) plus production value (the queues the building adds) TIMES the live economy headroom (USER 12-18: no more
	/// barracks when the money cannot feed another queue; all dynamic, no fixed preference). With the headroom open a cheap producer such as a barracks ranks at or near the top, next to a power
	/// plant while the power target needs one; with it closed the production term is zero and a producer is passed over while any other legal link exists (the link falls to the needed power plant,
	/// else the best reach per cost). Both weights are learned priors (crawl.link_reach_weight, crawl.link_prod_weight; the power need counts as one queue under the production weight).
	/// Integer arithmetic only (sync-safe). World-free, for the tests.
	/// </summary>
	public static class CrawlLinkNeed
	{
		public const string ReachKnob = "crawl.link_reach_weight";
		public const string ProdKnob = "crawl.link_prod_weight";
		public const int MinWeight = 0;
		public const int MaxWeight = 5000;

		/// <summary>One credit-for-footprint step: a link adds Footprint cells of reach for Cost credits; the reach term is cells per 1000 credits.</summary>
		const int ReachScale = 1000;

		/// <summary>One production queue is worth this many reach-per-1000-credits units at weight 1000 (a 300-credit, 6-cell barracks scores 20 reach + 30 queue).</summary>
		const int QueueUnit = 30;

		public enum Source { None, Queue, Scored }

		/// <summary>A legal crawl link (GivesBuildableArea, not a refinery, not fragile) with its footprint, cost and what it adds.</summary>
		public readonly struct Candidate
		{
			public readonly string Name;
			public readonly int Cost;
			public readonly int Footprint;

			/// <summary>Production queues the building adds; worth something only while the economy headroom is open.</summary>
			public readonly int Queues;

			/// <summary>1 for a power plant the power target admits (the supply the bot is short of), else 0; independent of the headroom.</summary>
			public readonly int Need;

			/// <summary>A power plant (positive default power). With a real power deficit only plants are the filler.</summary>
			public readonly bool Plant;

			public Candidate(string name, int cost, int footprint, int queues, int need = 0, bool plant = false)
			{
				Name = name;
				Cost = cost;
				Footprint = footprint;
				Queues = queues;
				Need = need;
				Plant = plant;
			}

			public bool IsProduction => Queues > 0;
		}

		public static int ClampWeight(int w) => Math.Max(MinWeight, Math.Min(MaxWeight, w));

		public const int HeadroomFull = 1000;

		/// <summary>The live headroom, per mille, 0 = the income cannot feed another queue, 1000 = open. Clamped.</summary>
		public static int ClampHeadroom(int h) => Math.Max(0, Math.Min(HeadroomFull, h));

		public static long Score(Candidate c, int headroomPermille, int reachWeight, int prodWeight) =>
			(long)reachWeight * ((long)Math.Max(0, c.Footprint) * ReachScale / Math.Max(1, c.Cost))
			+ (long)prodWeight * QueueUnit * ((long)Math.Max(0, c.Queues) * ClampHeadroom(headroomPermille) + (long)Math.Max(0, c.Need) * HeadroomFull) / HeadroomFull;

		/// <summary>
		/// The filler: the highest score among the candidates; with the headroom closed (0) producers are left out while any other legal link exists; ties keep the cheaper, then the lower name.
		/// The caller has already left out a power plant that does not fit the power target. Null when there is no candidate.
		/// </summary>
		public static Candidate? Choose(IReadOnlyList<Candidate> candidates, int headroomPermille, int reachWeight, int prodWeight, bool deficit = false)
		{
			// A real power deficit (ExcessPower < 0): the filler must be a plant while any plant is legal (F1 fix-forward, Fable 57553252). No plant legal = the normal pool, whose link is then NOT mandatory power.
			var plantsOnly = false;
			if (deficit)
				foreach (var c in candidates)
					plantsOnly |= c.Plant;

			var closed = ClampHeadroom(headroomPermille) == 0;
			var anyOther = false;
			if (closed)
				foreach (var c in candidates)
					anyOther |= !c.IsProduction && (!plantsOnly || c.Plant);

			Candidate? best = null;
			long bestScore = 0;
			foreach (var c in candidates)
			{
				if (plantsOnly && !c.Plant)
					continue;

				if (closed && anyOther && c.IsProduction)
					continue;

				var s = Score(c, headroomPermille, reachWeight, prodWeight);
				if (best == null || s > bestScore
					|| (s == bestScore && (c.Cost < best.Value.Cost || (c.Cost == best.Value.Cost && string.CompareOrdinal(c.Name, best.Value.Name) < 0))))
				{
					best = c;
					bestScore = s;
				}
			}

			return best;
		}

		/// <summary>
		/// F2 exit (Fable 57553252): when no filler has been published for <paramref name="boundTicks"/> (crawl.pause_bound_ticks, floored at the pause-bound minimum so a prior of 0 still has an exit)
		/// of continuous "none", the cheapest legal link is published (the crawl goes on; the power target yields, the bound is the decay). noneSince = -1: not in a "none" run.
		/// </summary>
		public static bool NoneBoundDue(int noneSince, int now, int boundTicks) =>
			noneSince >= 0 && now - noneSince >= CrawlAdmissionRule.ClampPauseBoundTicks(boundTicks);

		/// <summary>The link the none-bound exit publishes: the cheapest legal one, ties to the lower name. Null when nothing is legal.</summary>
		public static Candidate? Cheapest(IReadOnlyList<Candidate> legal)
		{
			Candidate? best = null;
			foreach (var c in legal)
				if (best == null || c.Cost < best.Value.Cost || (c.Cost == best.Value.Cost && string.CompareOrdinal(c.Name, best.Value.Name) < 0))
					best = c;

			return best;
		}
	}
}
