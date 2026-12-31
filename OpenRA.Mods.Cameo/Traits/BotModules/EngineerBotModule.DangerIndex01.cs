#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>ENG-CAPTURE-PERF-01: items binned by world position, so a circle query reads only the bins the circle touches. World-free and exact:
	/// the circle test and the distance are the ones World.FindActorsInCircle and EngineerBotModule.Danger use (2D for membership, 3D for the weight).</summary>
	public sealed class EngineerDangerIndex<T>
	{
		readonly Dictionary<long, List<(T Item, WPos Pos)>> bins = [];
		int binSize = 1;

		public int Count { get; private set; }

		public void Reset(int size)
		{
			foreach (var list in bins.Values)
				list.Clear();

			binSize = Math.Max(1, size);
			Count = 0;
		}

		public void Add(T item, WPos pos)
		{
			var key = Key(Bin(pos.X), Bin(pos.Y));
			if (!bins.TryGetValue(key, out var list))
				bins[key] = list = [];

			list.Add((item, pos));
			Count++;
		}

		// Floor division, so positions left of or above the origin land in their own bins.
		int Bin(int coord)
		{
			var q = coord / binSize;
			return coord % binSize < 0 ? q - 1 : q;
		}

		static long Key(int x, int y) => ((long)x << 32) | (uint)y;

		/// <summary>Sum of max(0, radius - distance) over the items inside the circle that `counts` accepts.</summary>
		public long Sum<TArg>(WPos centre, int radius, TArg arg, Func<T, TArg, bool> counts)
		{
			var sum = 0L;
			var inside = (long)radius * radius;
			var right = Bin(centre.X + radius);
			var bottom = Bin(centre.Y + radius);
			for (var x = Bin(centre.X - radius); x <= right; x++)
				for (var y = Bin(centre.Y - radius); y <= bottom; y++)
				{
					if (!bins.TryGetValue(Key(x, y), out var list))
						continue;

					foreach (var (item, pos) in list)
					{
						var d = centre - pos;
						if (d.HorizontalLengthSquared <= inside && counts(item, arg))
							sum += Math.Max(0, radius - d.Length);
					}
				}

			return sum;
		}

		/// <summary>ENGINEER-SEARCH-COST-01: adds every item that `counts` accepts to another index (its own Reset and bin size stay as they are).</summary>
		public void CopyTo<TArg>(EngineerDangerIndex<T> other, TArg arg, Func<T, TArg, bool> counts)
		{
			foreach (var list in bins.Values)
				foreach (var (item, pos) in list)
					if (counts(item, arg))
						other.Add(item, pos);
		}

		/// <summary>The number of items inside the circle that `counts` accepts.</summary>
		public int CountIn<TArg>(WPos centre, int radius, TArg arg, Func<T, TArg, bool> counts)
		{
			var n = 0;
			var inside = (long)radius * radius;
			var right = Bin(centre.X + radius);
			var bottom = Bin(centre.Y + radius);
			for (var x = Bin(centre.X - radius); x <= right; x++)
				for (var y = Bin(centre.Y - radius); y <= bottom; y++)
				{
					if (!bins.TryGetValue(Key(x, y), out var list))
						continue;

					foreach (var (item, pos) in list)
						if ((centre - pos).HorizontalLengthSquared <= inside && counts(item, arg))
							n++;
				}

			return n;
		}
	}

	public partial class EngineerBotModule
	{
		AblationLatch ablateDangerIndex; // ABLATE-01 hook er_danger_index (ENG-CAPTURE-PERF-01; DEV provider only; release = on): off = one world scan per cell and per target

		// ENG-CAPTURE-PERF-01: Danger and GuardingEnemies read the per-tick list instead of scanning the world for every cell and target.
		bool DangerIndexOn => Info.DangerIndex && !ablateDangerIndex.Off(player, AblationIds.EngDangerIndex);

		readonly EngineerDangerIndex<(Actor Unit, OpenRA.Player Judged)> dangerIndex = new();
		int dangerIndexTick = -1;

		static readonly Func<(Actor Unit, OpenRA.Player Judged), Actor, bool> DangerCounts = (it, capturer) =>
			!SquadManagerBotModuleCA.DisguiseFools(it.Unit, capturer.Owner.PlayerActor) &&
			capturer.Owner.RelationshipWith(it.Judged) == PlayerRelationship.Enemy && capturer.IsTargetableBy(it.Unit);

		static readonly Func<(Actor Unit, OpenRA.Player Judged), (OpenRA.Player Player, Actor Capturer), bool> GuardCounts = (it, a) =>
			!SquadManagerBotModuleCA.DisguiseFools(it.Unit, a.Player.PlayerActor) &&
			a.Player.RelationshipWith(it.Judged) == PlayerRelationship.Enemy && a.Capturer.IsTargetableBy(it.Unit);

		/// <summary>Every armed actor the module may judge, with the owner it was judged as, built on the first use in a world tick. The actors come from the
		/// same actor map FindActorsInCircle reads, and the capturer-dependent tests (relationship, targetable) stay in the query, so the answers are the scans' answers.</summary>
		EngineerDangerIndex<(Actor Unit, OpenRA.Player Judged)> DangerIndexNow()
		{
			if (dangerIndexTick == world.WorldTick)
				return dangerIndex;

			dangerIndexTick = world.WorldTick;
			dangerIndex.Reset(Info.EnemyAvoidanceRadius.Length);
			var far = new WVec(1 << 28, 1 << 28, 0);
			foreach (var u in world.ActorMap.ActorsInBox(WPos.Zero - far, WPos.Zero + far))
				if (u.Info.HasTraitInfo<AttackBaseInfo>() && Judge(u, out var judged))
					dangerIndex.Add((u, judged), u.CenterPosition);

			return dangerIndex;
		}

		// The visit bound (SafeRouteVisitBudget, 0 = none): the first-time danger values paid in this world tick across all searches.
		int dangerMissTick = -1;
		int dangerMisses;

		void NoteDangerMiss()
		{
			if (dangerMissTick != world.WorldTick)
			{
				dangerMissTick = world.WorldTick;
				dangerMisses = 0;
			}

			dangerMisses++;
		}

		int DangerMissesNow() => dangerMissTick == world.WorldTick ? dangerMisses : 0;

		/// <summary>True when a search must stop for this visit: the bound is set, it is spent, and the next cell would be a new evaluation.</summary>
		internal static bool VisitBudgetSpent(int limit, int misses, bool cached) => limit > 0 && misses >= limit && !cached;

#if CAMEO_DEV_LOGGING
		int dangerParitySeen;
		int dangerParityChecks;
		int dangerParityMismatches;

		/// <summary>Every 64th new danger value is computed again by the old world scan and compared. JudgeCore, so the check adds nothing to the refusal ledger. Never an input.</summary>
		void DangerParity(Actor capturer, WPos center, long sum)
		{
			if (++dangerParitySeen % 64 != 0)
				return;

			// PERF-UB-SHARED-LISTS-02 clock: the module timers and their 5 ms rows stand still while the check runs.
			using var check = OpenRA.Mods.CA.DevCheckClock.Check();
			var scan = 0L;
			foreach (var u in world.FindActorsInCircle(center, Info.EnemyAvoidanceRadius))
				if (u.Info.HasTraitInfo<AttackBaseInfo>() && JudgeCore(u, out var judged)
						&& !SquadManagerBotModuleCA.DisguiseFools(u, capturer.Owner.PlayerActor)
						&& capturer.Owner.RelationshipWith(judged) == PlayerRelationship.Enemy && capturer.IsTargetableBy(u))
					scan += Math.Max(0, Info.EnemyAvoidanceRadius.Length - (center - u.CenterPosition).Length);

			dangerParityChecks++;
			var bad = scan != sum;
			if (bad)
				dangerParityMismatches++;

			if (((bad && dangerParityMismatches <= 50) || dangerParityChecks == 1 || dangerParityChecks % 512 == 0) && CameoTelemetry.Enabled(world))
				Log.Write("debug", $"ENG-DANGER-PARITY-01 seat={player.InternalName} tick={world.WorldTick} result={(bad ? "MISMATCH" : "ok")} index={sum} scan={scan} listed={dangerIndex.Count} checks={dangerParityChecks} mismatches={dangerParityMismatches}");
		}
#endif
	}
}
