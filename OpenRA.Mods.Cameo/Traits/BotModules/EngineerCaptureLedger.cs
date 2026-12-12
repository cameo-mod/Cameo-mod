#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Text;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>Why a capture route call or target was passed over (ENG-FOG-COMPETENCE-01 D0a). Report-only labels.</summary>
	public enum EngRefusal
	{
		/// <summary>The safe-route search ran past SafeRouteExpansionBudget (a new overrun).</summary>
		RouteOverrun,

		/// <summary>The pair overran earlier and the overrun memory refused it without a search.</summary>
		OverrunMemo,

		/// <summary>The per-tick search cap deferred the call.</summary>
		CallCap,

		/// <summary>The route was found but its exposed cells passed MaxExposedRouteCells.</summary>
		Exposed,

		/// <summary>No route at all (no path, or the search found none) and no budget refusal.</summary>
		NoPath,

		/// <summary>A non-escort target had more armed defenders than StealthMaxDefenders.</summary>
		Guarded,

		/// <summary>A held site waited for its route-retry backoff.</summary>
		RetryHeld,

		/// <summary>The assignment failed (lease claim refused).</summary>
		AssignFailed,
	}

	/// <summary>The kind of a capture target, for the per-game counters. Report-only classes.</summary>
	public enum EngKind
	{
		Yard,
		Production,
		Refinery,
		Tech,
		Other,
	}

	/// <summary>Which half of the map a target lies in, by distance to the own start and the nearest enemy start. Report-only.</summary>
	public enum EngHalf
	{
		Own,
		Enemy,
	}

	/// <summary>
	/// ENG-FOG-COMPETENCE-01 D0a: per-game counters of the engineer capture module. Pure and measurement-only: nothing reads it for a decision, it
	/// draws no random number, holds no world reference and uses no clock. Route refusals are counted per CALL by reason and by caller
	/// (gate, rank, recheck, other); captures per class (value bucket, kind, half, enemy-owned) as attempts and successes; plus the tick of the first
	/// enemy-owned yard or production capture and of the first tech capture, and engineer-ticks (the normaliser). The value buckets and the kinds are
	/// REPORT groupings, not decision numbers.
	/// </summary>
	public sealed class EngineerCaptureLedger
	{
		public const int ValueBuckets = 6;
		public const int Callers = 4;

		static readonly int RefusalCount = Enum.GetValues(typeof(EngRefusal)).Length;
		static readonly int KindCount = Enum.GetValues(typeof(EngKind)).Length;
		static readonly int HalfCount = Enum.GetValues(typeof(EngHalf)).Length;

		readonly long[] refusals = new long[RefusalCount * Callers];
		readonly long[] attempts = new long[ValueBuckets * KindCount * HalfCount * 2];
		readonly long[] successes = new long[ValueBuckets * KindCount * HalfCount * 2];

		long engineerTicks;
		long lastSampleTick = -1;
		int lastLive;

		/// <summary>The tick of the first assignment, or -1.</summary>
		public long FirstAttemptTick { get; private set; } = -1;

		/// <summary>The tick of the first successful capture of an enemy-owned yard or production building, or -1.</summary>
		public long FirstEnemyBaseCaptureTick { get; private set; } = -1;

		/// <summary>The tick of the first successful capture of a tech site, or -1.</summary>
		public long FirstTechCaptureTick { get; private set; } = -1;

		/// <summary>Maps a target value to one of the six report buckets (0 = none, then by size). Report grouping only.</summary>
		public static int ValueBucket(int value) =>
			value <= 0 ? 0 : value < 500 ? 1 : value < 1000 ? 2 : value < 2000 ? 3 : value < 4000 ? 4 : 5;

		/// <summary>Own half when the target is at least as near the own start as the nearest enemy start. Squared distances.</summary>
		public static EngHalf HalfOf(long distanceToOwnSq, long distanceToNearestEnemySq) =>
			distanceToOwnSq <= distanceToNearestEnemySq ? EngHalf.Own : EngHalf.Enemy;

		static int Index(int bucket, EngKind kind, EngHalf half, bool enemyOwned) =>
			(((Math.Clamp(bucket, 0, ValueBuckets - 1) * KindCount) + (int)kind) * HalfCount + (int)half) * 2 + (enemyOwned ? 1 : 0);

		/// <summary>Counts one refusal. <paramref name="caller"/> is 0 gate, 1 rank, 2 recheck, 3 other (anything else counts as other).</summary>
		public void Refuse(EngRefusal reason, int caller)
		{
			var c = caller < 0 || caller >= Callers ? Callers - 1 : caller;
			refusals[(int)reason * Callers + c]++;
		}

		/// <summary>The caller index for a SafeRoute caller label.</summary>
		public static int CallerIndex(string caller) => caller switch
		{
			"gate" => 0,
			"rank" => 1,
			"recheck" => 2,
			_ => 3,
		};

		public long Refusals(EngRefusal reason)
		{
			long sum = 0;
			for (var c = 0; c < Callers; c++)
				sum += refusals[(int)reason * Callers + c];

			return sum;
		}

		public long Refusals(EngRefusal reason, int caller) => refusals[(int)reason * Callers + caller];

		/// <summary>One capture assignment.</summary>
		public void Attempt(long tick, int value, EngKind kind, EngHalf half, bool enemyOwned)
		{
			attempts[Index(ValueBucket(value), kind, half, enemyOwned)]++;
			if (FirstAttemptTick < 0)
				FirstAttemptTick = tick;
		}

		/// <summary>The end of one capture attempt. Only a success enters <see cref="Successes"/> and the first-capture ticks.</summary>
		public void Result(long tick, int value, EngKind kind, EngHalf half, bool enemyOwned, bool success)
		{
			if (!success)
				return;

			successes[Index(ValueBucket(value), kind, half, enemyOwned)]++;
			if (enemyOwned && (kind == EngKind.Yard || kind == EngKind.Production) && FirstEnemyBaseCaptureTick < 0)
				FirstEnemyBaseCaptureTick = tick;

			if (kind == EngKind.Tech && FirstTechCaptureTick < 0)
				FirstTechCaptureTick = tick;
		}

		/// <summary>Attempts in one class.</summary>
		public long Attempts(int bucket, EngKind kind, EngHalf half, bool enemyOwned) => attempts[Index(bucket, kind, half, enemyOwned)];

		/// <summary>Successes in one class.</summary>
		public long Successes(int bucket, EngKind kind, EngHalf half, bool enemyOwned) => successes[Index(bucket, kind, half, enemyOwned)];

		public long TotalAttempts()
		{
			long sum = 0;
			foreach (var a in attempts)
				sum += a;

			return sum;
		}

		public long TotalSuccesses()
		{
			long sum = 0;
			foreach (var s in successes)
				sum += s;

			return sum;
		}

		/// <summary>Attempts or successes of enemy-owned targets in the enemy half (the number the USER asked about).</summary>
		public long EnemyHalfEnemyOwned(bool successesNotAttempts)
		{
			long sum = 0;
			var source = successesNotAttempts ? successes : attempts;
			for (var b = 0; b < ValueBuckets; b++)
				for (var k = 0; k < KindCount; k++)
					sum += source[Index(b, (EngKind)k, EngHalf.Enemy, true)];

			return sum;
		}

		/// <summary>Engineer-ticks: the step function of the live engineer count, summed over the ticks between samples (the normaliser).
		/// The count holds until the next sample; a tick that does not advance adds nothing.</summary>
		public void SampleEngineers(long tick, int live)
		{
			if (tick < 0 || tick < lastSampleTick)
				return;

			if (lastSampleTick >= 0 && tick > lastSampleTick)
				engineerTicks += (long)Math.Max(0, lastLive) * (tick - lastSampleTick);

			lastSampleTick = tick;
			lastLive = live;
		}

		/// <summary>Engineer-ticks up to the last sample.</summary>
		public long EngineerTicks => engineerTicks;

		/// <summary>One cumulative summary line (no allocation outside this call, which runs once per summary interval).</summary>
		public string Summary(long tick)
		{
			var sb = new StringBuilder();
			sb.Append("attempts=").Append(TotalAttempts());
			sb.Append(" successes=").Append(TotalSuccesses());
			sb.Append(" enemy_half_enemy_attempts=").Append(EnemyHalfEnemyOwned(false));
			sb.Append(" enemy_half_enemy_successes=").Append(EnemyHalfEnemyOwned(true));
			sb.Append(" first_attempt=").Append(FirstAttemptTick);
			sb.Append(" first_enemy_base_capture=").Append(FirstEnemyBaseCaptureTick);
			sb.Append(" first_tech_capture=").Append(FirstTechCaptureTick);
			sb.Append(" engineer_ticks=").Append(engineerTicks);
			sb.Append(" game_tick=").Append(tick);
			foreach (EngRefusal r in Enum.GetValues(typeof(EngRefusal)))
			{
				sb.Append(' ').Append(r).Append('=').Append(Refusals(r));
				sb.Append('[');
				for (var c = 0; c < Callers; c++)
					sb.Append(c == 0 ? string.Empty : ",").Append(Refusals(r, c));
				sb.Append(']');
			}

			return sb.ToString();
		}

		/// <summary>The per-class rows: one string per class that has an attempt or a success, "bucket=B kind=K half=H enemy=E attempts=A successes=S".</summary>
		public System.Collections.Generic.List<string> ClassRows()
		{
			var rows = new System.Collections.Generic.List<string>();
			for (var b = 0; b < ValueBuckets; b++)
				for (var k = 0; k < KindCount; k++)
					for (var h = 0; h < HalfCount; h++)
						for (var e = 0; e < 2; e++)
						{
							var i = Index(b, (EngKind)k, (EngHalf)h, e == 1);
							if (attempts[i] == 0 && successes[i] == 0)
								continue;

							rows.Add($"bucket={b} kind={(EngKind)k} half={(EngHalf)h} enemy_owned={e} attempts={attempts[i]} successes={successes[i]}");
						}

			return rows;
		}
	}
}
