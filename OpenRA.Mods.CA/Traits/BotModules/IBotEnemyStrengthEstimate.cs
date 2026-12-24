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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// BOT_ARMY_ESTIMATE E1-b (design a6f14862 section 3, addenda 03 and 05): the one seam through which a bot module reads the estimate of the enemy's army.
	/// Fog honest: every number is built from what the bot's team saw, from the bot's own kills and from the bot's own production figures. Nothing about an
	/// enemy's internal state is read, so the same numbers hold against a human player.
	/// </summary>
	public interface IBotEnemyStrengthEstimate
	{
		/// <summary>The switch is on, the bot observes through fog and the last pass wrote every living enemy (ESTIMATE_EMPTY_NOT_ZERO_01). A reader keeps its own value when false: a missing
		/// estimate must never read as "no enemy".</summary>
		bool Armed { get; }

		/// <summary>World tick of the published pass. The values are as of that tick.</summary>
		int Tick { get; }

		/// <summary>The published pass, whole. A reader that needs several values for one decision takes this reference once and reads them all from it, so it never
		/// mixes two passes. Null while not armed.</summary>
		// Never keep this reference across passes: the two frames are reused in place, so a kept one is rewritten by the next pass. Read it, use it, drop it.
		EnemyEstimateFrame Current { get; }

		/// <summary>The slot of a player in <see cref="Current"/>; -1 for a player the estimate does not know.</summary>
		int Slot(OpenRA.Player player);

		/// <summary>Located + Unlocated + unseen army value of one enemy. 0 for a defeated enemy and for a player that is not an enemy.</summary>
		long EnemyArmy(OpenRA.Player enemy);

		/// <summary>The sum of <see cref="EnemyArmy"/> over the living enemies.</summary>
		long EnemyArmyTotal { get; }

		/// <summary>The part of <see cref="EnemyArmy"/> the bot cannot place: Unlocated (aged) + the unseen pool.</summary>
		long UnlocatedArmy(OpenRA.Player enemy);

		/// <summary>The share of every living enemy's unlocated army that is assumed near <paramref name="cell"/> (design 3.2). O(enemies x spawn points), integers only.</summary>
		long UnlocatedAt(CPos cell);

		/// <summary>The value of the enemy's army in view at the pass.</summary>
		long SeenNow(OpenRA.Player enemy);

		/// <summary>Ticks from the last sighting of the enemy's army to the pass; int.MaxValue when it was never seen.</summary>
		int AgeTicks(OpenRA.Player enemy);

		/// <summary>The assumed army production of the enemy per tick, times 1000 (design 2.4).</summary>
		long ProductionRateMilli(OpenRA.Player enemy);

#if CAMEO_DEV_LOGGING
		bool TryEstimateRow(int tick, bool regular, ref bool held, out int capped)
		{
			capped = 0;
			return false;
		}
#endif
	}

	/// <summary>
	/// One published pass of the estimate (E1-b, addendum 05 items 2 and 4). Pure: slots are player indices, no world is read. Two frames exist per bot; the pass
	/// fills the back one and the host swaps one reference, so a reader sees the previous pass or the new one, never a half-written one. All arrays are allocated
	/// once and rewritten in place: a pass allocates nothing. The candidate start cells are part of the frame, so new values never meet old candidates.
	/// </summary>
	public sealed class EnemyEstimateFrame
	{
		readonly bool[] enemy;
		readonly bool[] expected;
		readonly long[] army;
		readonly long[] unlocated;
		readonly long[] seenNow;
		readonly long[] rateMilli;
		readonly int[] sightTick;
		readonly bool[] hasBase;
		readonly CPos[] basePoint;
		readonly CPos[] candidates;

		public int Slots => enemy.Length;
		public int Tick { get; private set; }
		public long Total { get; private set; }
		public CPos Home { get; private set; }
		public int PlacePermille { get; private set; }

		/// <summary>The logical length of the candidate array (cells written by this pass).</summary>
		public int CandidateCount { get; private set; }

		/// <summary>The candidate storage, for the test that it is never replaced. Only the first <see cref="CandidateCount"/> cells are valid.</summary>
		public CPos[] CandidateStorage => candidates;

		public EnemyEstimateFrame(int slots, int spawnPoints)
		{
			slots = System.Math.Max(0, slots);
			enemy = new bool[slots];
			expected = new bool[slots];
			army = new long[slots];
			unlocated = new long[slots];
			seenNow = new long[slots];
			rateMilli = new long[slots];
			sightTick = new int[slots];
			hasBase = new bool[slots];
			basePoint = new CPos[slots];
			candidates = new CPos[System.Math.Max(0, spawnPoints)];
		}

		/// <summary>Starts a pass: every slot is cleared and the candidate list is empty. The relations of this pass are whatever the caller writes after this.</summary>
		public void Begin(int tick, CPos home, int placePermille)
		{
			Tick = tick;
			Home = home;
			PlacePermille = System.Math.Clamp(placePermille, 0, 1000);
			Total = 0;
			CandidateCount = 0;
			System.Array.Clear(enemy, 0, enemy.Length);
			System.Array.Clear(expected, 0, expected.Length);
		}

		/// <summary>A map start cell that is not a home cell of the viewer's team, in map spawn order. A cell beyond the storage is dropped (it cannot happen: the storage is the map's spawn count).</summary>
		public void AddCandidate(CPos cell)
		{
			if (CandidateCount < candidates.Length)
				candidates[CandidateCount++] = cell;
		}

		/// <summary>One living enemy's numbers of this pass. A slot outside the frame is ignored. Negative inputs count as 0.</summary>
		public void SetEnemy(int slot, long armyValue, long unlocatedValue, long seenNowValue, long productionRateMilli, int lastSightTick, bool baseKnown, CPos baseCentre)
		{
			if (slot < 0 || slot >= enemy.Length)
				return;

			if (enemy[slot])
				Total -= army[slot];

			enemy[slot] = true;
			army[slot] = System.Math.Max(0, armyValue);
			unlocated[slot] = System.Math.Max(0, unlocatedValue);
			seenNow[slot] = System.Math.Max(0, seenNowValue);
			rateMilli[slot] = System.Math.Max(0, productionRateMilli);
			sightTick[slot] = lastSightTick;
			hasBase[slot] = baseKnown;
			basePoint[slot] = baseCentre;
			Total = SatAdd(Total, army[slot]);
		}

		/// <summary>ESTIMATE_EMPTY_NOT_ZERO_01: a living enemy this pass must write. A slot outside the frame is ignored. A defeated enemy is not expected: it reads 0.</summary>
		public void ExpectEnemy(int slot)
		{
			if (slot >= 0 && slot < expected.Length)
				expected[slot] = true;
		}

		/// <summary>Every expected enemy was written. False = at least one living enemy would read 0 only because nothing fed it, so the pass must not be published.</summary>
		public bool Complete()
		{
			for (var slot = 0; slot < enemy.Length; slot++)
				if (expected[slot] && !enemy[slot])
					return false;

			return true;
		}

		bool Known(int slot) => slot >= 0 && slot < enemy.Length && enemy[slot];

		/// <summary>The enemy's base point of this pass (the mean cell of its remembered base buildings; never a path target). False when the slot is no living enemy or no base building is remembered.</summary>
		public bool TryBasePoint(int slot, out CPos cell)
		{
			var known = Known(slot) && hasBase[slot];
			cell = known ? basePoint[slot] : default;
			return known;
		}

		public long Army(int slot) => Known(slot) ? army[slot] : 0;
		public long Unlocated(int slot) => Known(slot) ? unlocated[slot] : 0;
		public long SeenNow(int slot) => Known(slot) ? seenNow[slot] : 0;
		public long RateMilli(int slot) => Known(slot) ? rateMilli[slot] : 0;
		public int AgeTicks(int slot) => Known(slot) && sightTick[slot] >= 0 ? System.Math.Max(0, Tick - sightTick[slot]) : int.MaxValue;

		/// <summary>
		/// Sum over the living enemies of Unlocated x ShareAt(cell) x PlacePermille / 10^6 (design 3.2). The enemy's base point is the centre (a mean point, possibly empty ground between two bases: never a path target) of its remembered base
		/// buildings; with none, the nearest candidate start cell; with no candidate either, the share is the neutral 500. Bounded by slots x candidates, no
		/// allocation. Products and the sum saturate at long.MaxValue, so no input can wrap. The caller clamps the cell to the map.
		/// </summary>
		public long UnlocatedAt(CPos cell)
		{
			long total = 0;
			var own = Distance(cell, Home);
			for (var slot = 0; slot < enemy.Length; slot++)
			{
				if (!enemy[slot] || unlocated[slot] <= 0)
					continue;

				var hasPoint = hasBase[slot];
				long toEnemy = 0;
				if (hasPoint)
					toEnemy = Distance(cell, basePoint[slot]);
				else if (CandidateCount > 0)
				{
					// The nearest candidate; a tie cannot change the value, because only the distance is used.
					var best = long.MaxValue;
					for (var i = 0; i < CandidateCount; i++)
					{
						var d = SquaredDistance(cell, candidates[i]);
						if (d < best)
							best = d;
					}

					toEnemy = Exts.ISqrt(best);
					hasPoint = true;
				}

				var part = SatMul(SatMul(unlocated[slot], ShareAt(own, toEnemy, hasPoint)), PlacePermille) / 1000000;
				total = SatAdd(total, part);
			}

			return total;
		}

		/// <summary>The share per mille of an enemy's unlocated army assumed at a cell: 1000 x dOwn / (dOwn + dEnemy). No base point, or both distances 0: the neutral 500.</summary>
		public static int ShareAt(long distanceToOwnHome, long distanceToEnemyPoint, bool hasEnemyPoint)
		{
			if (!hasEnemyPoint)
				return 500;

			var sum = distanceToOwnHome + distanceToEnemyPoint;
			return sum <= 0 ? 500 : (int)(1000 * distanceToOwnHome / sum);
		}

		static long SquaredDistance(CPos a, CPos b)
		{
			long dx = a.X - b.X, dy = a.Y - b.Y;
			return dx * dx + dy * dy;
		}

		static long Distance(CPos a, CPos b) => Exts.ISqrt(SquaredDistance(a, b));

		/// <summary>a x b for non-negative inputs, long.MaxValue instead of an overflow (checked before the multiplication).</summary>
		public static long SatMul(long a, long b)
		{
			if (a <= 0 || b <= 0)
				return 0;

			return a > long.MaxValue / b ? long.MaxValue : a * b;
		}

		/// <summary>a + b for non-negative inputs, long.MaxValue instead of an overflow (checked before the addition).</summary>
		public static long SatAdd(long a, long b)
		{
			if (a < 0)
				a = 0;
			if (b < 0)
				b = 0;

			return a > long.MaxValue - b ? long.MaxValue : a + b;
		}
	}
}
