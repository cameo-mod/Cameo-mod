#if CAMEO_DEV_LOGGING
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// ROUTE-REASON-01 (planner): part 2 (one row per change of the MCV refusal reason) and (a) (one row when a queued MCV starts building).
	// Observation only; DEV build only. Every method returns at once unless the decision log is on.
	public partial class ExpansionPlannerBotModule
	{
		string lastMcvReasonDev;

		string mcvBaselineTypeDev;
		HashSet<ProductionItem> mcvBaselineDev;
		int mcvBaselineTickDev;
		readonly List<McvWaitDev> mcvWaitsDev = new();

		sealed class McvWaitDev
		{
			public ProductionItem Item;
			public ProductionQueue Queue;
			public int QueuedTick;
			public string Ahead;
			public string LastHead;
			public readonly List<string> Heads = new();
		}

		bool McvRowsDev => decisionHub?.Decisions.Enabled == true;

		// Part 2: called at each early return of RequestMcv. Writes a row only when the reason differs from the last one written.
		void NoteMcvReasonDev(string reason, int tick)
		{
			if (!McvRowsDev || reason == lastMcvReasonDev)
				return;

			lastMcvReasonDev = reason;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "mcv_refusal")
				.Str("reason", reason));
		}

		// (a): called once before each MCV request. Records the MCV items already queued, so the new one can be found on a later pass.
		void BeginMcvWaitDev(string type, int tick)
		{
			if (!McvRowsDev)
				return;

			mcvBaselineTypeDev = type;
			mcvBaselineTickDev = tick;
			mcvBaselineDev = new HashSet<ProductionItem>();
			foreach (var tp in world.ActorsWithTrait<ProductionQueue>())
				if (tp.Actor.Owner == player && tp.Trait.Enabled)
					foreach (var i in tp.Trait.AllQueued())
						if (i.Item == type)
							mcvBaselineDev.Add(i);
		}

		// (a): called at the top of every planner MCV pass. Finds the new item, reports its start (or removal before the start), and the queue heads seen while it waited.
		void PollMcvWaitsDev()
		{
			if (!McvRowsDev || (mcvBaselineDev == null && mcvWaitsDev.Count == 0))
				return;

			var now = world.WorldTick;
			if (mcvBaselineDev != null)
			{
				var found = false;
				foreach (var tp in world.ActorsWithTrait<ProductionQueue>())
				{
					if (tp.Actor.Owner != player || !tp.Trait.Enabled)
						continue;

					var list = tp.Trait.AllQueued().ToList();
					for (var k = 0; k < list.Count; k++)
					{
						if (list[k].Item != mcvBaselineTypeDev || mcvBaselineDev.Contains(list[k]))
							continue;

						var ahead = list.Take(k).Select(i => i.Item).ToList();
						mcvWaitsDev.Add(new McvWaitDev
						{
							Item = list[k],
							Queue = tp.Trait,
							QueuedTick = mcvBaselineTickDev,
							Ahead = ahead.Count == 0 ? "none" : string.Join(",", ahead),
						});
						found = true;
					}
				}

				if (found || now - mcvBaselineTickDev > 300)
					mcvBaselineDev = null;
			}

			for (var w = mcvWaitsDev.Count - 1; w >= 0; w--)
			{
				var m = mcvWaitsDev[w];
				if (m.Item.Started)
				{
					decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, ModuleId)
						.Int("seat", Seat)
						.Str("decision", "mcv_queue_start")
						.Str("reason", "started_building")
						.Str("item", m.Item.Item)
						.Int("queued_tick", m.QueuedTick)
						.Int("seen_tick", now)
						.Int("waited", now - m.QueuedTick)
						.Str("ahead", m.Ahead)
						.Str("heads", string.Join(",", m.Heads)));
					mcvWaitsDev.RemoveAt(w);
					continue;
				}

				if (!m.Queue.AllQueued().Any(i => ReferenceEquals(i, m.Item)))
				{
					decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, ModuleId)
						.Int("seat", Seat)
						.Str("decision", "mcv_queue_gone")
						.Str("reason", "left_queue_unstarted")
						.Str("item", m.Item.Item)
						.Int("queued_tick", m.QueuedTick)
						.Int("seen_tick", now)
						.Str("ahead", m.Ahead)
						.Str("heads", string.Join(",", m.Heads)));
					mcvWaitsDev.RemoveAt(w);
					continue;
				}

				var head = m.Queue.CurrentItem()?.Item;
				if (head != null && head != m.LastHead)
				{
					m.LastHead = head;
					if (m.Heads.Count < 12)
						m.Heads.Add(head);
				}
			}
		}
	}
}
#endif
