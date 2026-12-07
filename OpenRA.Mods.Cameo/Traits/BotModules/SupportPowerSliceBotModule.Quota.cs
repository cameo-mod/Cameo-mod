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
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	/// <summary>
	/// PERF-PLAYTEST-01 (row sp_quota, switch WorkQuota): the slice scan metered in work units, not candidates.
	/// The 12-07 6v6 playtest had 288 ms calls. Two costs escaped the candidate count: the whole-world legality filter ran in the tick a scan began,
	/// and each candidate's score ran area queries of up to 22 cells over a dense late-game base. Here one run per power goes through three phases, all on one shared
	/// budget of WorkPerTick units per bot tick: collect (one unit per legality check of the actor snapshot), score (one unit per area query and one per actor or
	/// frozen actor it returns), and the final check. The choice rule is the slice's (SupportPowerSliceScan, the engine's rule term for term), and the score is the engine's.
	/// A tick always spends at least one unit, so every scan ends. Work is counted, never timed: the result is the same on every machine.
	/// </summary>
	public partial class SupportPowerSliceBotModule
	{
		sealed class QuotaRun
		{
			public readonly List<Actor> Snapshot;
			public readonly List<Actor> Candidates = [];
			public readonly int StartTick;
			public int Cursor;
			public SupportPowerSliceScan<Actor> Scan;
			public WPos BestPos;

			public QuotaRun(List<Actor> snapshot, int startTick)
			{
				Snapshot = snapshot;
				StartTick = startTick;
			}
		}

		readonly Dictionary<SupportPowerInstance, QuotaRun> quotaRuns = [];
		AblationLatch ablateQuota;
		int work;

		bool QuotaOn => Info.WorkQuota && !ablateQuota.Off(player, AblationIds.SupportPowerQuota);

		void QuotaTick(IBot bot, int now)
		{
			work = Math.Max(1, Info.WorkPerTick);

			foreach (var sp in supportPowerManager.Powers.Values)
			{
				if (sp.Disabled || !sp.Ready || !decisions.TryGetValue(sp.Info.OrderName, out var decision))
				{
					quotaRuns.Remove(sp);
					continue;
				}

				if (nextScanTick.TryGetValue(sp, out var at) && now < at)
					continue;

				if (work <= 0)
					continue;

				if (!quotaRuns.TryGetValue(sp, out var run))
				{
					if (sp.Info.Cost != 0 && playerResource.Cash + playerResource.Resources < sp.Info.Cost)
					{
						nextScanTick[sp] = now + decision.GetNextScanTime(random);
						NoteSupportPower(sp, "no_cash", null, WPos.Zero, decision);
						continue;
					}

					// Copying the trait index is one pass of references; the legality check of each actor is the metered work.
					run = new QuotaRun(new List<Actor>(world.ActorsHavingTrait<IOccupySpace>()), now);
					quotaRuns[sp] = run;
				}

				// Collect: the engine's candidate rule (Legal), in snapshot order, one unit each.
				while (run.Scan == null && work > 0)
				{
					if (run.Cursor >= run.Snapshot.Count)
					{
						run.Scan = new SupportPowerSliceScan<Actor>(run.Candidates, run.StartTick);
						break;
					}

					var a = run.Snapshot[run.Cursor++];
					work--;
					if (Legal(a, decision))
						run.Candidates.Add(a);
				}

				if (run.Scan == null)
					continue;

				// Score: one candidate per step, while the budget lasts. A candidate that left the legal set is skipped, as in the slice.
				var scan = run.Scan;
				Func<Actor, bool> stillValid = a => { work--; return Legal(a, decision); };
				Func<Actor, int> score = a => MeteredAttractiveness(decision, a.CenterPosition);
				Action<Actor> onBest = a => run.BestPos = a.CenterPosition;
				while (!scan.Done && work > 0)
					scan.Step(1, stillValid, score, decision.MinimumAttractiveness, onBest);

				// The final check costs work as well; with none left it waits for the next tick.
				if (!scan.Done || work <= 0)
					continue;

				quotaRuns.Remove(sp);

				// A run that began and ended in this tick saw one world state and needs no second look, as in the slice.
				var found = scan.HasBest && (run.StartTick == now || QuotaStillWorthIt(sp, run, decision));
				if (!found)
				{
					nextScanTick[sp] = now + decision.GetNextScanTime(random);
					NoteSupportPower(sp, "no_target", scan, run.BestPos, decision);
					continue;
				}

				// Valid target found: the same short wait and the same order as the engine module.
				nextScanTick[sp] = now + 10;
				bot.QueueOrder(
					new Order(sp.Key, supportPowerManager.Self, Target.FromCell(world, world.Map.CellContaining(run.BestPos)), false)
					{ SuppressVisualFeedback = true, ExtraData = uint.MaxValue });
				NoteSupportPower(sp, "fired", scan, run.BestPos, decision);
			}
		}

		// StillWorthIt of the slice, with the metered score.
		bool QuotaStillWorthIt(SupportPowerInstance sp, QuotaRun run, SupportPowerDecisionAS decision)
		{
			work--;
			return Legal(run.Scan.Best, decision) &&
				(sp.Info.Cost == 0 || playerResource.Cash + playerResource.Resources >= sp.Info.Cost) &&
				MeteredAttractiveness(decision, run.BestPos) >= decision.MinimumAttractiveness;
		}

		// SupportPowerDecisionAS.GetAttractiveness(WPos, Player) term for term (engine/OpenRA.Mods.AS/Traits/BotModules/BotModuleLogic/SupportPowerDecisionAS.cs),
		// with one unit of work per area query and per actor or frozen actor scored. Same sum, same int arithmetic, same order.
		int MeteredAttractiveness(SupportPowerDecisionAS decision, WPos pos)
		{
			var answer = 0;
			var targetTile = world.Map.CellContaining(pos);
			if (!world.Map.Contains(targetTile))
				return 0;

			foreach (var consideration in decision.Considerations)
			{
				var radiusToUse = new WDist(consideration.CheckRadius.Length);

				work--;
				foreach (var scrutinized in world.FindActorsInCircle(pos, radiusToUse))
				{
					work--;
					answer += consideration.GetAttractiveness(scrutinized, player.RelationshipWith(scrutinized.Owner), player, decision.IgnoreVisibility);
				}

				var delta = new WVec(radiusToUse, radiusToUse, WDist.Zero);
				var tl = world.Map.CellContaining(pos - delta);
				var br = world.Map.CellContaining(pos + delta);

				work--;
				foreach (var scrutinized in player.FrozenActorLayer.FrozenActorsInRegion(new CellRegion(world.Map.Grid.Type, tl, br)))
				{
					work--;
					answer += consideration.GetAttractiveness(scrutinized, player.RelationshipWith(scrutinized.Owner), player);
				}
			}

			return answer;
		}
	}
}
