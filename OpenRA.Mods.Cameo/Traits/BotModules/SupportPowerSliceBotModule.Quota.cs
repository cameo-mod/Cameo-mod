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
	/// and each candidate's score ran area queries of up to 22 cells over a dense late-game base. Each power's scan is a SupportPowerQuotaRun: collect (one unit per
	/// legality check of the actor snapshot), score (one unit per area query and one per actor or frozen actor scored) and the final check, all on one shared budget
	/// of WorkPerTick units per bot tick. The run takes a unit only while one is left and stops inside a candidate's score when the budget is gone, so a tick never
	/// spends more than WorkPerTick (ChatGPT S5 section 5). The choice rule is the engine's, and so is the score. A tick always has at least one unit, so every scan ends.
	/// The powers take turns at the head of the tick, so one long scan cannot hold the budget for the others.
	/// </summary>
	public partial class SupportPowerSliceBotModule
	{
		// The engine world as the run reads it, for one power's scan.
		sealed class QuotaWorld : ISupportPowerQuotaWorld<Actor, WPos, object>
		{
			readonly SupportPowerSliceBotModule module;
			readonly SupportPowerInstance power;
			readonly SupportPowerDecisionAS decision;

			public QuotaWorld(SupportPowerSliceBotModule module, SupportPowerInstance power, SupportPowerDecisionAS decision)
			{
				this.module = module;
				this.power = power;
				this.decision = decision;
			}

			public int Considerations => decision.Considerations.Count;
			public int Minimum => decision.MinimumAttractiveness;
			public bool Legal(Actor candidate) => module.Legal(candidate, decision);

			public bool Affordable() =>
				power.Info.Cost == 0 || module.playerResource.Cash + module.playerResource.Resources >= power.Info.Cost;

			public WPos PositionOf(Actor candidate) => candidate.CenterPosition;

			public bool OnMap(WPos pos) => module.world.Map.Contains(module.world.Map.CellContaining(pos));

			// The two queries of SupportPowerDecisionAS.GetAttractiveness(WPos, Player) (engine/OpenRA.Mods.AS/Traits/BotModules/BotModuleLogic/SupportPowerDecisionAS.cs), as they are there.
			public void Query(WPos pos, int index, bool frozen, List<object> into)
			{
				var world = module.world;
				var radiusToUse = new WDist(decision.Considerations[index].CheckRadius.Length);
				if (!frozen)
				{
					foreach (var scrutinized in world.FindActorsInCircle(pos, radiusToUse))
						into.Add(scrutinized);

					return;
				}

				var delta = new WVec(radiusToUse, radiusToUse, WDist.Zero);
				var tl = world.Map.CellContaining(pos - delta);
				var br = world.Map.CellContaining(pos + delta);
				foreach (var scrutinized in module.player.FrozenActorLayer.FrozenActorsInRegion(new CellRegion(world.Map.Grid.Type, tl, br)))
					into.Add(scrutinized);
			}

			// The engine's term for one actor or frozen actor. An item found in an earlier tick that has left the world since then scores nothing.
			public int Score(object item, int index, bool frozen, bool resumed)
			{
				var consideration = decision.Considerations[index];
				var player = module.player;
				if (frozen)
				{
					var fa = (FrozenActor)item;
					if (resumed && !fa.IsValid)
						return 0;

					return consideration.GetAttractiveness(fa, player.RelationshipWith(fa.Owner), player);
				}

				var a = (Actor)item;
				if (resumed && (a.IsDead || !a.IsInWorld))
					return 0;

				return consideration.GetAttractiveness(a, player.RelationshipWith(a.Owner), player, decision.IgnoreVisibility);
			}
		}

		sealed class QuotaScan
		{
			public readonly SupportPowerQuotaRun<Actor, WPos, object> Run;
			public readonly QuotaWorld World;

			public QuotaScan(SupportPowerQuotaRun<Actor, WPos, object> run, QuotaWorld world)
			{
				Run = run;
				World = world;
			}
		}

		readonly Dictionary<SupportPowerInstance, QuotaScan> quotaRuns = [];
		readonly List<SupportPowerInstance> quotaOrder = [];
		AblationLatch ablateQuota;
		int work;
		int quotaTurn;

		bool QuotaOn => Info.WorkQuota && !ablateQuota.Off(player, AblationIds.SupportPowerQuota);

		void QuotaTick(IBot bot, int now)
		{
			work = Math.Max(1, Info.WorkPerTick);

			// Each tick the next power goes first.
			quotaOrder.Clear();
			quotaOrder.AddRange(supportPowerManager.Powers.Values);
			var count = quotaOrder.Count;
			var first = count == 0 ? 0 : (int)((uint)quotaTurn++ % (uint)count);

			// The actor snapshot of this tick, shared by every scan that begins in it (a scan only reads it).
			List<Actor> snapshot = null;

			for (var i = 0; i < count; i++)
			{
				var sp = quotaOrder[(first + i) % count];
				if (sp.Disabled || !sp.Ready || !decisions.TryGetValue(sp.Info.OrderName, out var decision))
				{
					quotaRuns.Remove(sp);
					continue;
				}

				if (nextScanTick.TryGetValue(sp, out var at) && now < at)
					continue;

				if (work <= 0)
					continue;

				if (!quotaRuns.TryGetValue(sp, out var scan))
				{
					if (sp.Info.Cost != 0 && playerResource.Cash + playerResource.Resources < sp.Info.Cost)
					{
						nextScanTick[sp] = now + decision.GetNextScanTime(random);
						NoteSupportPower(sp, "no_cash", false, 0, false, 0, 0, WPos.Zero, decision);
						continue;
					}

					// Copying the trait index is one pass of references, once per tick at most; the legality check of each actor is the metered work.
					snapshot ??= new List<Actor>(world.ActorsHavingTrait<IOccupySpace>());
					scan = new QuotaScan(new SupportPowerQuotaRun<Actor, WPos, object>(snapshot, now), new QuotaWorld(this, sp, decision));
					quotaRuns[sp] = scan;
				}

				var run = scan.Run;
				run.Step(scan.World, ref work, now);
				if (!run.Done)
					continue;

				quotaRuns.Remove(sp);
				if (!run.Found)
				{
					nextScanTick[sp] = now + decision.GetNextScanTime(random);
					NoteSupportPower(sp, "no_target", true, run.CandidateCount, run.HasBest, run.BestScore, run.StartTick, run.BestPos, decision);
					continue;
				}

				// Valid target found: the same short wait and the same order as the engine module.
				nextScanTick[sp] = now + 10;
				bot.QueueOrder(
					new Order(sp.Key, supportPowerManager.Self, Target.FromCell(world, world.Map.CellContaining(run.BestPos)), false)
					{ SuppressVisualFeedback = true, ExtraData = uint.MaxValue });
				NoteSupportPower(sp, "fired", true, run.CandidateCount, run.HasBest, run.BestScore, run.StartTick, run.BestPos, decision);
			}
		}
	}
}
