#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING || CAMEO_DEV_TEST_COMPILE
using System;
using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits
{
	/// <summary>
	/// SPLASH-SPREAD-01 step 0 (DEV only): how much of a bot's losses comes from hits that strike two or more of its units at once. All hits of one attacker in one
	/// tick are one group. Pure logic: no world, no orders; damage is the unit's price times the share of its health, in thousandths of a credit.
	/// </summary>
	public sealed class SplashHitTracker
	{
		public const int SumEveryTicks = 1500;
		public const int RowGapTicks = 25;
		public const int MaxRows = 400;

		public const int Push = 0;
		public const int Guard = 1;
		public const int OtherSquad = 2;
		public const int NoSquad = 3;
		public const int KindCount = 4;

		static readonly string[] KindNames = ["push", "guard", "other_squad", "no_squad"];

		public static string KindName(int kind) => KindNames[kind];

		/// <summary>One damage notice of an own unit. SquadUnits = the size of its squad (0 = none), Value = its price.</summary>
		public readonly record struct Hit(uint Attacker, string AttackerType, uint Victim, int Kind, int SquadUnits, int X, int Y, long Damage, bool Dead, int Value);

		/// <summary>One group with two or more victims. Kind = where most of its damage fell, SpanCells = the largest distance between two victims along one axis.</summary>
		public readonly record struct GroupRow(int HitTick, uint Attacker, string AttackerType, int Kind, int Victims, int SquadUnits, int SpanCells, long Damage, int Deaths, long Lost);

		/// <summary>Totals of one kind since the start of the game; Multi = the part that groups with two or more victims did.</summary>
		public struct Total
		{
			public int Groups, MultiGroups, Deaths, MultiDeaths;
			public long Damage, MultiDamage, Lost, MultiLost;
		}

		sealed class Group
		{
			public readonly HashSet<uint> Victims = new();
			public readonly long[] Damage = new long[KindCount];
			public readonly long[] Lost = new long[KindCount];
			public readonly int[] Deaths = new int[KindCount];
			public uint Attacker;
			public string AttackerType;
			public int SquadUnits, MinX, MaxX, MinY, MaxY;

			public void Reset(in Hit first)
			{
				Victims.Clear();
				Array.Clear(Damage);
				Array.Clear(Lost);
				Array.Clear(Deaths);
				Attacker = first.Attacker;
				AttackerType = first.AttackerType;
				SquadUnits = 0;
				MinX = MaxX = first.X;
				MinY = MaxY = first.Y;
			}
		}

		readonly Action<int, GroupRow> writeRow;
		readonly Action<int, int, Total> writeSum;
		readonly Dictionary<uint, Group> open = new();
		readonly Stack<Group> spare = new();
		readonly Total[] totals = new Total[KindCount];
		readonly bool[] changed = new bool[KindCount];
		int openTick = -1;
		int nextSumTick = SumEveryTicks;
		int lastRowTick = -RowGapTicks;
		int rows;

		/// <summary>Both sinks get the current tick first; the row carries the tick of the hit itself.</summary>
		public SplashHitTracker(Action<int, GroupRow> writeRow, Action<int, int, Total> writeSum)
		{
			this.writeRow = writeRow;
			this.writeSum = writeSum;
		}

		public void Add(int tick, in Hit hit)
		{
			if (tick != openTick)
			{
				Close(tick);
				openTick = tick;
			}

			if (tick >= nextSumTick)
			{
				WriteSums(tick);
				nextSumTick = tick + SumEveryTicks;
			}

			if (!open.TryGetValue(hit.Attacker, out var group))
			{
				group = spare.Count > 0 ? spare.Pop() : new Group();
				group.Reset(hit);
				open.Add(hit.Attacker, group);
			}

			group.Victims.Add(hit.Victim);
			group.Damage[hit.Kind] += hit.Damage;
			if (hit.Dead)
			{
				group.Deaths[hit.Kind]++;
				group.Lost[hit.Kind] += hit.Value;
			}

			group.SquadUnits = Math.Max(group.SquadUnits, hit.SquadUnits);
			group.MinX = Math.Min(group.MinX, hit.X);
			group.MaxX = Math.Max(group.MaxX, hit.X);
			group.MinY = Math.Min(group.MinY, hit.Y);
			group.MaxY = Math.Max(group.MaxY, hit.Y);
		}

		/// <summary>Game end: the open groups and the last totals. A second call writes nothing.</summary>
		public void Flush(int tick)
		{
			Close(tick);
			WriteSums(tick);
		}

		// Every group of the last tick goes into the totals; the largest one with two or more victims becomes the row of that tick.
		void Close(int tick)
		{
			GroupRow? largest = null;
			foreach (var group in open.Values)
			{
				var multi = group.Victims.Count >= 2;
				var main = 0;
				long damage = 0, lost = 0;
				var deaths = 0;
				for (var k = 0; k < KindCount; k++)
				{
					if (group.Damage[k] > group.Damage[main])
						main = k;

					damage += group.Damage[k];
					lost += group.Lost[k];
					deaths += group.Deaths[k];

					ref var total = ref totals[k];
					total.Damage += group.Damage[k];
					total.Lost += group.Lost[k];
					total.Deaths += group.Deaths[k];
					if (multi)
					{
						total.MultiDamage += group.Damage[k];
						total.MultiLost += group.Lost[k];
						total.MultiDeaths += group.Deaths[k];
					}

					changed[k] |= group.Damage[k] > 0 || group.Deaths[k] > 0;
				}

				totals[main].Groups++;
				changed[main] = true;
				if (multi)
				{
					totals[main].MultiGroups++;
					if (largest == null || damage > largest.Value.Damage || (damage == largest.Value.Damage && group.Attacker < largest.Value.Attacker))
						largest = new GroupRow(openTick, group.Attacker, group.AttackerType, main, group.Victims.Count, group.SquadUnits,
							Math.Max(group.MaxX - group.MinX, group.MaxY - group.MinY), damage, deaths, lost);
				}

				spare.Push(group);
			}

			open.Clear();
			if (largest == null || rows >= MaxRows || openTick - lastRowTick < RowGapTicks)
				return;

			rows++;
			lastRowTick = openTick;
			writeRow(tick, largest.Value);
		}

		void WriteSums(int tick)
		{
			for (var k = 0; k < KindCount; k++)
			{
				if (!changed[k])
					continue;

				changed[k] = false;
				writeSum(tick, k, totals[k]);
			}
		}
	}
}
#endif
