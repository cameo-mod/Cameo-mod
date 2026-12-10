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
	/// CRAWL-LINK-01 F2 (ablation row crawl_link_commitment; S21_RULING_01 ruling 6, which replaced the per-bot cap): the per-bot ledger of paid crawl links that have not yet produced frontier
	/// progress. TF-1 (<see cref="ExpansionPlannerBotModule.CrawlLinkAllowance"/>) opens a fresh episode for every new target field, so in the 12-10 6v6 one bot paid links toward 57 fields. This
	/// ledger is NOT reset by a field switch: a paid link stays OUTSTANDING until real frontier progress settles it (on any field), or until it has gone <c>writeOffReplans</c> re-plans without
	/// progress, when it is written off and the NON-PROGRESS STREAK grows. Progress settles everything and ends the streak.
	/// Admission is NOT a hard cap: with nothing outstanding a link is always admitted, so the ledger can delay a link but never refuse the only one the crawl needs (mandatory power bypasses it
	/// in the caller). With links outstanding, one more is admitted while the outstanding cost plus its cost fits the allowance, and every write-off in the streak halves the allowance.
	/// Pure and world-free, for the tests.
	/// </summary>
	public sealed class CrawlLinkCommitment
	{
		/// <summary>The learned allowance (credits of paid-but-unsettled link spend). Read through IBotLearnedKnobs; release plays the accepted snapshot, training is DEV-only.</summary>
		public const string AllowanceKnob = "crawl.link_commit_allowance";

		/// <summary>The bounds of the learned allowance. 0 = one outstanding link at a time, never fewer.</summary>
		public const int MinAllowance = 0;
		public const int MaxAllowance = 20000;

		/// <summary>The streak stops growing here: the allowance is already 0 long before (any allowance up to <see cref="MaxAllowance"/> shifted right by 16 is 0).</summary>
		public const int MaxStreak = 16;

		struct Entry
		{
			public int Cost;
			public int Age;
		}

		readonly List<Entry> outstanding = new();

		/// <summary>The cost of the paid links not yet settled by progress nor written off.</summary>
		public int OutstandingCost { get; private set; }

		/// <summary>The paid links not yet settled by progress nor written off.</summary>
		public int OutstandingCount => outstanding.Count;

		/// <summary>Links written off without progress since the last progress (at most <see cref="MaxStreak"/>).</summary>
		public int Streak { get; private set; }

		/// <summary>Links written off and links settled over the match (DEV counters for the credit).</summary>
		public int WrittenOff { get; private set; }
		public int Settled { get; private set; }

		/// <summary>The allowance the caller resolved, clamped to the knob bounds (the prior when no snapshot holds the knob).</summary>
		public static int ClampAllowance(int allowance) => Math.Clamp(allowance, MinAllowance, MaxAllowance);

		/// <summary>The allowance after the streak: halved once per written-off link since the last progress.</summary>
		public static int EffectiveAllowance(int allowance, int streak) =>
			ClampAllowance(allowance) >> Math.Clamp(streak, 0, MaxStreak);

		/// <summary>One paid link (cost below 0 counts as 0). Called where TF-1 marks a claim paid, so the ledger sees exactly the links the per-target allowance charges.</summary>
		public void Paid(int cost)
		{
			outstanding.Add(new Entry { Cost = Math.Max(0, cost) });
			OutstandingCost = SaturateAdd(OutstandingCost, Math.Max(0, cost));
		}

		/// <summary>Real frontier progress (on any field): every outstanding link is settled and the streak ends. Returns the links settled.</summary>
		public int Progress()
		{
			var settled = outstanding.Count;
			Settled = SaturateAdd(Settled, settled);
			outstanding.Clear();
			OutstandingCost = 0;
			Streak = 0;
			return settled;
		}

		/// <summary>
		/// One re-plan without progress: every outstanding link ages, and one that reaches <paramref name="writeOffReplans"/> is written off (it leaves the outstanding cost and the streak
		/// grows by one). <paramref name="writeOffReplans"/> of 0 or less writes nothing off. Returns the links written off.
		/// </summary>
		public int Replan(int writeOffReplans)
		{
			if (writeOffReplans <= 0 || outstanding.Count == 0)
				return 0;

			var written = 0;
			for (var i = outstanding.Count - 1; i >= 0; i--)
			{
				var e = outstanding[i];
				e.Age++;
				if (e.Age < writeOffReplans)
				{
					outstanding[i] = e;
					continue;
				}

				outstanding.RemoveAt(i);
				OutstandingCost = Math.Max(0, OutstandingCost - e.Cost);
				Streak = Math.Min(MaxStreak, Streak + 1);
				written++;
			}

			WrittenOff = SaturateAdd(WrittenOff, written);
			return written;
		}

		/// <summary>
		/// Whether one more optional link of <paramref name="cost"/> may be admitted: always with nothing outstanding (never blocks the one link the crawl needs), else while the outstanding cost
		/// plus <paramref name="cost"/> fits the allowance after the streak.
		/// </summary>
		public bool Admits(int cost, int allowance) =>
			outstanding.Count == 0 || (long)OutstandingCost + Math.Max(0, cost) <= EffectiveAllowance(allowance, Streak);

		static int SaturateAdd(int a, int b) => (int)Math.Min(int.MaxValue, (long)a + b);
	}
}
