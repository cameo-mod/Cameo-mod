// SPDX-License-Identifier: GPL-3.0-or-later
#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;
using Clock = System.Diagnostics.Stopwatch;
using LegKey = (OpenRA.CPos Dock, OpenRA.CPos Patch, string Locomotor, bool Outbound);

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class ExpansionPlannerBotModule
	{
		// EXPANSION-VERDICT-count. No path, actor, callback or live collection is retained.
		sealed class OrderCostDev
		{
			public bool Active, Measured;
			public long Start, CoreEnd, Distance, Build, MissStart, Representatives, Work;
			public int Fields, Candidates, Cells, Mates;

			public void Begin(bool active)
			{
				Active = active;
				Measured = false;
				Distance = Build = MissStart = Representatives = Work = 0;
				Fields = Candidates = Cells = Mates = 0;
				Start = CoreEnd = active ? Clock.GetTimestamp() : 0;
			}

			public void Candidate(long start, int cells, int mates, bool first)
			{
				Representatives += Clock.GetTimestamp() - start;
				Candidates++;
				Work += (long)cells * mates;
				if (first)
				{
					Fields++;
					Cells += cells;
					Mates += mates;
				}
			}
		}

		struct PlannerStageDev
		{
			long ticks, peak;
			int slow;

			public void Add(long elapsed)
			{
				ticks += elapsed;
				peak = Math.Max(peak, elapsed);
				if (elapsed * 200 >= Clock.Frequency)
					slow++;
			}

			public string Print(string name) =>
				$"{name}_us={PlannerUs(ticks)} {name}_max_us={PlannerUs(peak)} {name}_slow={slow}";
		}

		static long PlannerUs(long ticks) => (long)(ticks * (1000000.0 / Clock.Frequency));

		struct PlannerWindowDev
		{
			public PlannerStageDev Total, Lookup, Rebuild, Representative, Other, FieldOrder, Probe;
			public int Orders, MemoHits, Misses, Fields, Candidates, Cells, Mates;
			public long Work;
			public int Searches, Hits, Cut, NoPath, Invalidated, Retried, Opened, CutAgain, Reverse, ReverseOpen, Overflow;
			public int Idle, DueIdle, DueCapped, BudgetStops;
			public long RetryTicks, IdleSlots;
		}

		PlannerWindowDev plannerWindow;
		int plannerRows, plannerDetails, plannerWindowStart = 11;
		int plannerLiveCuts, plannerEarliest, plannerAffected, plannerFields, plannerEpoch, plannerAnchor;
		readonly Dictionary<int, (int Epoch, int Due)> plannerDue = new();
		readonly Dictionary<int, int> plannerFieldEpoch = new();
		readonly HashSet<LegKey> plannerRetry = new();

		void FinishOrderDev()
		{
			var p = claimDistanceMemo.Cost;
			if (!p.Active)
				return;

			var end = Clock.GetTimestamp();
			p.Active = false;
			var total = end - p.Start;
			var other = p.CoreEnd - p.Start - p.Distance - p.Representatives;
			ref var w = ref plannerWindow;
			w.Orders++;
			w.Total.Add(total);
			w.Lookup.Add(p.Distance - p.Build);
			w.Rebuild.Add(p.Build);
			w.Representative.Add(p.Representatives);
			w.Other.Add(other);
			w.FieldOrder.Add(end - p.CoreEnd);
			if (p.Measured && p.MissStart == 0)
				w.MemoHits++;
			if (p.MissStart != 0)
				w.Misses++;
			w.Fields += p.Fields;
			w.Candidates += p.Candidates;
			w.Cells += p.Cells;
			w.Mates += p.Mates;
			w.Work += p.Work;
			if (total * 200 < Clock.Frequency || plannerDetails >= 64)
				return;

			plannerDetails++;
			Log.Write("debug", $"EXP-ORDER-09 seat={player.InternalName} tick={world.WorldTick} version={coverageVersion} replan=1 total_us={PlannerUs(total)}" +
				$" lookup_us={PlannerUs(p.Distance - p.Build)} rebuild_us={PlannerUs(p.Build)} miss={p.MissStart != 0} rep_us={PlannerUs(p.Representatives)} other_us={PlannerUs(other)} field_order_us={PlannerUs(end - p.CoreEnd)}" +
				$" fields={p.Fields} candidates={p.Candidates} repeats={p.Candidates - p.Fields} cells={p.Cells} mates={p.Mates} work={p.Work}");
		}

		void ResetCutAssociationsDev()
		{
			plannerEpoch++;
			plannerEarliest = plannerAffected = plannerFields = 0;
		}

		void RememberCutDev(int due)
		{
			if (due > 0 && (!plannerDue.TryGetValue(plannerAnchor, out var saved) || saved.Epoch != plannerEpoch || due < saved.Due))
				plannerDue[plannerAnchor] = (plannerEpoch, due);
		}

		void RecordUnservedDev(int anchor)
		{
			if (!plannerDue.TryGetValue(anchor, out var stamp) || stamp.Epoch != plannerEpoch)
				return;

			plannerAffected++;
			if (plannerEarliest == 0 || stamp.Due < plannerEarliest)
				plannerEarliest = stamp.Due;
			if (anchor >= anchorFieldIds.Length)
				return;

			var field = anchorFieldIds[anchor];
			if (field >= 0 && (!plannerFieldEpoch.TryGetValue(field, out var seen) || seen != plannerEpoch))
			{
				plannerFieldEpoch[field] = plannerEpoch;
				plannerFields++;
			}
		}

		void RetireLegDev(LegKey key, RefineryRouteWitness old)
		{
			if (old.CutOffUntil <= 0)
				return;

			plannerLiveCuts--;
			if (world.WorldTick <= 10)
				return;

			plannerWindow.Invalidated++;
			if (plannerRetry.Count < 4096)
				plannerRetry.Add(key);
			else
				plannerWindow.Overflow++;
		}

		void RecordLegDev(LegKey key, RefineryRouteWitness result, long start)
		{
			var elapsed = Clock.GetTimestamp() - start;
			if (result.CutOffUntil > 0)
			{
				plannerLiveCuts++;
				RememberCutDev(result.CutOffUntil);
			}

			if (world.WorldTick <= 10)
				return;

			ref var w = ref plannerWindow;
			w.Searches++;
			w.Probe.Add(elapsed);
			if (result.CutOffUntil > 0)
				w.Cut++;
			else if (!result.Reachable)
				w.NoPath++;

			if (!plannerRetry.Remove(key))
				return;

			w.Retried++;
			w.RetryTicks += elapsed;
			if (result.Reachable)
				w.Opened++;
			else if (result.CutOffUntil > 0)
				w.CutAgain++;
			if (routeWitnesses.TryGetValue((key.Dock, key.Patch, key.Locomotor, !key.Outbound), out var reverse) && reverse.Version == coverageVersion)
			{
				w.Reverse++;
				if (reverse.Reachable)
					w.ReverseOpen++;
			}
		}

		void FlushPlannerDev()
		{
			var tick = world.WorldTick - 1;
			if (tick <= 10 || plannerRows >= 128 || tick - plannerWindowStart < 999 || !CameoTelemetry.Enabled(world))
				return;

			var w = plannerWindow;
			plannerRows++;
			var age = plannerEarliest == 0 ? -1 : Math.Max(-1, tick - plannerEarliest);
			Log.Write("debug", $"EXP-VERDICT-09 seat={player.InternalName} from={plannerWindowStart} tick={tick} version={coverageVersion} window={plannerRows}" +
				$" orders={w.Orders} memo_hits={w.MemoHits} misses={w.Misses} {w.Total.Print("order")} {w.Lookup.Print("lookup")} {w.Rebuild.Print("rebuild")}" +
				$" {w.Representative.Print("rep")} {w.Other.Print("other")} {w.FieldOrder.Print("field_order")} fields={w.Fields} candidates={w.Candidates}" +
				$" repeats={w.Candidates - w.Fields} cells={w.Cells} mates={w.Mates} work={w.Work} searches={w.Searches} {w.Probe.Print("probe")}" +
				$" hits={w.Hits} cut_new={w.Cut} no_path={w.NoPath} cut_live={plannerLiveCuts} cut_anchors={plannerAffected} cut_fields={plannerFields}" +
				$" oldest_due_age={age} idle={w.Idle} idle_slots={w.IdleSlots} due_idle={w.DueIdle} due_capped={w.DueCapped} cap_stops={w.BudgetStops} invalidated={w.Invalidated} retries={w.Retried}" +
				$" opened={w.Opened} cut_again={w.CutAgain} reverse_cached={w.Reverse} reverse_open={w.ReverseOpen} retry_us={PlannerUs(w.RetryTicks)} history_dropped={w.Overflow} pending={coveragePendingAnchors}");
			plannerWindowStart = tick + 1;
			plannerWindow = default;
		}
	}
}
#endif
