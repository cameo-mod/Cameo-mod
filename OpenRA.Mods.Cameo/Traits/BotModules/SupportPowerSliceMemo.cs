#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits
{
	/// <summary>
	/// SUPPORTPOWER-SLICE-02: the engine's place score (SupportPowerDecisionAS.GetAttractiveness(WPos, Player)) with two things remembered, and nothing else changed.
	/// The engine walks, for every consideration, the actors in a circle and the frozen actors in a square, and adds one weight per actor. Measured with slice 01 on
	/// (game PT-M2): 3.7 to 13.6 ms for ONE place, because every consideration repeats the walk and every place near the last one weighs the same actors again.
	/// Remembered here: (1) the weight of an actor for a consideration, for the length of one bot tick (the weight does not depend on the place, and nothing in the world
	/// changes inside one bot tick); (2) the list of actors for a radius, for the length of one place (considerations with the same radius get the same list).
	/// The sum is taken in the engine's order (consideration by consideration, actors then frozen actors), so every partial sum is the engine's, overflow included.
	/// No engine type here: the unit test drives it with plain values and compares it with the engine's loop written out.
	/// </summary>
	public sealed class SupportPowerSliceMemo<TConsideration, TActor, TFrozen>
	{
		readonly Dictionary<(TConsideration, TActor), int> actorWeights = [];
		readonly Dictionary<(TConsideration, TFrozen), int> frozenWeights = [];

		// The lists of one place, one entry per distinct radius, reused from place to place.
		readonly List<int> radii = [];
		readonly List<List<TActor>> actorLists = [];
		readonly List<List<TFrozen>> frozenLists = [];

		/// <summary>Weights computed in this bot tick (DEV diagnostics).</summary>
		public int Computed { get; private set; }

		/// <summary>Weights reused in this bot tick (DEV diagnostics).</summary>
		public int Reused { get; private set; }

		/// <summary>World queries made in this bot tick, one per distinct radius per place and kind (DEV diagnostics).</summary>
		public int Queries { get; private set; }

		/// <summary>A new bot tick: every remembered weight is dropped. Must be called before the first score of a bot tick.</summary>
		public void NewTick()
		{
			actorWeights.Clear();
			frozenWeights.Clear();
			Computed = Reused = Queries = 0;
		}

		/// <summary>
		/// The score of one place. `actorsIn` and `frozenIn` are the engine's two queries for a radius at this place; each is called once per distinct radius.
		/// `actorWeight` and `frozenWeight` are the engine's per-target functions; each is called once per (consideration, target) per bot tick.
		/// </summary>
		public int Score(IReadOnlyList<TConsideration> considerations, Func<TConsideration, int> radiusOf,
			Func<int, IEnumerable<TActor>> actorsIn, Func<int, IEnumerable<TFrozen>> frozenIn,
			Func<TConsideration, TActor, int> actorWeight, Func<TConsideration, TFrozen, int> frozenWeight)
		{
			radii.Clear();
			var answer = 0;
			for (var c = 0; c < considerations.Count; c++)
			{
				var consideration = considerations[c];
				var radius = radiusOf(consideration);
				var slot = radii.IndexOf(radius);
				if (slot < 0)
				{
					slot = radii.Count;
					radii.Add(radius);
					if (actorLists.Count <= slot)
					{
						actorLists.Add([]);
						frozenLists.Add([]);
					}

					actorLists[slot].Clear();
					actorLists[slot].AddRange(actorsIn(radius));
					frozenLists[slot].Clear();
					frozenLists[slot].AddRange(frozenIn(radius));
					Queries += 2;
				}

				unchecked
				{
					foreach (var actor in actorLists[slot])
					{
						if (!actorWeights.TryGetValue((consideration, actor), out var weight))
						{
							weight = actorWeight(consideration, actor);
							actorWeights.Add((consideration, actor), weight);
							Computed++;
						}
						else
							Reused++;

						answer += weight;
					}

					foreach (var frozen in frozenLists[slot])
					{
						if (!frozenWeights.TryGetValue((consideration, frozen), out var weight))
						{
							weight = frozenWeight(consideration, frozen);
							frozenWeights.Add((consideration, frozen), weight);
							Computed++;
						}
						else
							Reused++;

						answer += weight;
					}
				}
			}

			return answer;
		}
	}
}
