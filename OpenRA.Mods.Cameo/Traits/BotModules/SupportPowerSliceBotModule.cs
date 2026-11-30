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
using System.Linq;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[TraitLocation(SystemActors.Player)]
	[Desc("SUPPORTPOWER-SLICE-01 (row sp_slice, default off): the bot's support power target scan, a bounded number of candidates per bot tick.",
		"While it is active it grants ActiveCondition, which the yaml uses to switch the engine's SupportPowerBotASModule instances off.",
		"Waits are counted in world ticks, and a scan that runs over several ticks orders a target only if it is still legal, affordable and attractive at the end.",
		"It has no decisions of its own: it uses the Decisions of every SupportPowerBotASModule declared on the player actor (so it must require a condition under which all of them apply).")]
	public class SupportPowerSliceBotModuleInfo : ConditionalTraitInfo, Requires<SupportPowerManagerInfo>
	{
		[Desc("The switch. Off (the default) = this module does nothing and the engine module runs as before.")]
		public readonly bool SliceEnabled = false;

		[Desc("Candidates scored per bot tick, shared by all powers that are scanning. 0 or less = no limit (the whole scan in one tick, as the engine module does).")]
		public readonly int CandidatesPerTick = 32;

		[Desc("SUPPORTPOWER-SLICE-02 (row sp_slice_memo, default off): score a place with the engine's sum, but weigh each actor once per bot tick",
			"and ask the world once per distinct radius per place. Off = the engine's own function is called for every place, as in slice 01. The scores are the same.")]
		public readonly bool ScoreMemo = false;

		[Desc("DEV builds only: also call the engine's function for every place scored with the memo, and log every difference. It doubles the cost, so it is for a parity game, never for a timing game.")]
		public readonly bool ScoreMemoOracle = false;

		[GrantedConditionReference]
		[Desc("Granted on the player actor while the module is active.")]
		public readonly string ActiveCondition = "sp-slice";

		public override object Create(ActorInitializer init) { return new SupportPowerSliceBotModule(init.Self, this); }
	}

	public class SupportPowerSliceBotModule : ConditionalTrait<SupportPowerSliceBotModuleInfo>, IBotTick
	{
		// One power's scan in progress: the candidates as they were when the scan began, and the position the best one had when it was scored.
		sealed class Running
		{
			public readonly SupportPowerSliceScan<Actor> Scan;
			public WPos BestPos;

			public Running(SupportPowerSliceScan<Actor> scan) { Scan = scan; }
		}

		readonly Actor self;
		readonly World world;
		readonly OpenRA.Player player;
		readonly MersenneTwister random;
		readonly Dictionary<string, SupportPowerDecisionAS> decisions = [];
		readonly Dictionary<SupportPowerInstance, int> nextScanTick = [];
		readonly Dictionary<SupportPowerInstance, Running> running = [];
		readonly List<SupportPowerInstance> stale = [];
		PlayerResources playerResource;
		SupportPowerManager supportPowerManager;
		AblationLatch ablate;
		AblationLatch ablateMemo;
		int activeToken = Actor.InvalidConditionToken;

		// SUPPORTPOWER-SLICE-02: the remembered weights of one bot tick, and the engine's queries and weight functions as delegates made once.
		// scorePos and scoreDecision are the place and the decision of the score in progress (fields, so that scoring a place allocates no closure).
		readonly SupportPowerSliceMemo<SupportPowerDecisionAS.Consideration, Actor, FrozenActor> memo = new();
		readonly Func<SupportPowerDecisionAS.Consideration, int> radiusOf;
		readonly Func<int, IEnumerable<Actor>> actorsIn;
		readonly Func<int, IEnumerable<FrozenActor>> frozenIn;
		readonly Func<SupportPowerDecisionAS.Consideration, Actor, int> actorWeight;
		readonly Func<SupportPowerDecisionAS.Consideration, FrozenActor, int> frozenWeight;
		SupportPowerDecisionAS scoreDecision;
		WPos scorePos;
		bool memoOn;
		int oracleChecked;
		int oracleMismatch;

		public SupportPowerSliceBotModule(Actor self, SupportPowerSliceBotModuleInfo info)
			: base(info)
		{
			this.self = self;
			world = self.World;
			player = self.Owner;

			// The engine module's stream (same salt): it is switched off while this module is active, and this module draws nothing while it is not.
			random = BotRandom.Create(world, player, 0x17);

			// The engine's two queries and two weight calls (SupportPowerDecisionAS.GetAttractiveness), term for term.
			radiusOf = c => c.CheckRadius.Length;
			actorsIn = r => world.FindActorsInCircle(scorePos, new WDist(r));
			frozenIn = r =>
			{
				var radiusToUse = new WDist(r);
				var delta = new WVec(radiusToUse, radiusToUse, WDist.Zero);
				var tl = world.Map.CellContaining(scorePos - delta);
				var br = world.Map.CellContaining(scorePos + delta);
				return player.FrozenActorLayer.FrozenActorsInRegion(new CellRegion(world.Map.Grid.Type, tl, br));
			};
			actorWeight = (c, a) => c.GetAttractiveness(a, player.RelationshipWith(a.Owner), player, scoreDecision.IgnoreVisibility);
			frozenWeight = (c, f) => c.GetAttractiveness(f, player.RelationshipWith(f.Owner), player);
		}

		bool Active => Info.SliceEnabled && !ablate.Off(player, AblationIds.SupportPowerSlice);

		bool MemoOn => Info.ScoreMemo && !ablateMemo.Off(player, AblationIds.SupportPowerSliceMemo);

		// The score of one place. Memo off = the engine's function. Memo on = the same sum in the same order (SupportPowerSliceMemo), behind the engine's own map test.
		// A consideration belongs to exactly one decision, so the decision's IgnoreVisibility is fixed for every remembered weight of that consideration.
		int Score(SupportPowerDecisionAS decision, WPos pos)
		{
			if (!memoOn)
				return decision.GetAttractiveness(pos, player);

			if (!world.Map.Contains(world.Map.CellContaining(pos)))
				return 0;

			scoreDecision = decision;
			scorePos = pos;
			var score = memo.Score(decision.Considerations, radiusOf, actorsIn, frozenIn, actorWeight, frozenWeight);
			OracleCheck(decision, pos, score);
			return score;
		}

		protected override void TraitEnabled(Actor self)
		{
			supportPowerManager = player.PlayerActor.Trait<SupportPowerManager>();
			playerResource = player.PlayerActor.Trait<PlayerResources>();
			decisions.Clear();
			foreach (var source in player.PlayerActor.Info.TraitInfos<SupportPowerBotASModuleInfo>())
				foreach (var decision in source.Decisions)
					decisions.TryAdd(decision.OrderName, decision);
		}

		protected override void TraitDisabled(Actor self)
		{
			if (activeToken != Actor.InvalidConditionToken)
				activeToken = self.RevokeCondition(activeToken);

			running.Clear();

			// Sonnet N3: nothing is remembered past the module's active time (the weights hold actor references).
			ForgetMemo();
		}

		void ForgetMemo()
		{
			if (!memoOn)
				return;

			memo.NewTick();
			memoOn = false;
		}

		void IBotTick.BotTick(IBot bot)
		{
			if (!Active)
			{
				ForgetMemo();
				return;
			}

			if (activeToken == Actor.InvalidConditionToken)
				activeToken = self.GrantCondition(Info.ActiveCondition);

			// Nothing in the world changes inside one bot tick, so a weight is good until the next one. A new bot tick forgets them all.
			// The tick the memo goes from on to off forgets them too (Sonnet delta N3), so no actor reference stays behind.
			var wasOn = memoOn;
			memoOn = MemoOn;
			if (memoOn || wasOn)
				memo.NewTick();

			var unlimited = Info.CandidatesPerTick <= 0;
			var budget = Info.CandidatesPerTick;
			var now = world.WorldTick;

			foreach (var sp in supportPowerManager.Powers.Values)
			{
				if (sp.Disabled || !sp.Ready || !decisions.TryGetValue(sp.Info.OrderName, out var decision))
				{
					running.Remove(sp);
					continue;
				}

				// A recent attempt (no target, no money, or an order just issued): wait. The wait is in world ticks. The engine module counts calls, and ModularBot replays it
				// Clock.Elapsed times per gated visit (EngineReplay), so its wait is world ticks as well; this module is not in that list and must not be.
				if (nextScanTick.TryGetValue(sp, out var at) && now < at)
					continue;

				if (!running.TryGetValue(sp, out var run))
				{
					if (!unlimited && budget <= 0)
						continue;

					if (sp.Info.Cost != 0 && playerResource.Cash + playerResource.Resources < sp.Info.Cost)
					{
						nextScanTick[sp] = now + decision.GetNextScanTime(random);
						continue;
					}

					run = new Running(new SupportPowerSliceScan<Actor>(Candidates(decision), now));
					running[sp] = run;
				}

				if (!unlimited && budget <= 0)
					continue;

				var examined = run.Scan.Step(unlimited ? 0 : budget,
					a => Legal(a, decision),
					a => Score(decision, a.CenterPosition),
					decision.MinimumAttractiveness,
					a => run.BestPos = a.CenterPosition);
				budget -= examined;

				if (!run.Scan.Done)
					continue;

				running.Remove(sp);

				// A scan that took more than one tick scored its best a while ago: the place must still be worth it now. A one-tick scan is the engine's loop and needs no second look.
				var found = run.Scan.HasBest && (run.Scan.StartTick == now || StillWorthIt(sp, run, decision));
				ScanLog(sp, run, found);
				if (!found)
				{
					nextScanTick[sp] = now + decision.GetNextScanTime(random);
					continue;
				}

				// Valid target found: the same short wait and the same order as the engine module.
				nextScanTick[sp] = now + 10;
				bot.QueueOrder(
					new Order(sp.Key, supportPowerManager.Self, Target.FromCell(world, world.Map.CellContaining(run.BestPos)), false)
					{ SuppressVisualFeedback = true, ExtraData = uint.MaxValue });
			}

			// Powers that no longer exist
			foreach (var sp in nextScanTick.Keys)
				if (!supportPowerManager.Powers.ContainsKey(sp.Key))
					stale.Add(sp);

			foreach (var sp in running.Keys)
				if (!supportPowerManager.Powers.ContainsKey(sp.Key))
					stale.Add(sp);

			foreach (var sp in stale)
			{
				nextScanTick.Remove(sp);
				running.Remove(sp);
			}

			stale.Clear();
			MemoLog();
		}

		// The end of a scan that ran over several ticks (Haiku review F1): the best actor must still be a legal candidate, the power must still be affordable,
		// and the place it was scored at must still reach the minimum. None of this can change inside one tick, so the one-tick scan skips it.
		bool StillWorthIt(SupportPowerInstance sp, Running run, SupportPowerDecisionAS decision) =>
			Legal(run.Scan.Best, decision) &&
			(sp.Info.Cost == 0 || playerResource.Cash + playerResource.Resources >= sp.Info.Cost) &&
			Score(decision, run.BestPos) >= decision.MinimumAttractiveness;

		// The engine module's candidate rule (FindAttackLocationToSupportPower), unchanged: nothing is a candidate here that is not one there.
		bool Legal(Actor x, SupportPowerDecisionAS decision) =>
			x.IsInWorld && !x.IsDead &&
			(decision.IgnoreVisibility || x.CanBeViewedByPlayer(player)) &&
			decision.Against.HasRelationship(player.RelationshipWith(x.Owner)) &&
			decision.Types.Overlaps(x.GetEnabledTargetTypes());

		List<Actor> Candidates(SupportPowerDecisionAS decision) =>
			world.ActorsHavingTrait<IOccupySpace>().Where(x => Legal(x, decision)).ToList();

		// DEV parity check (ScoreMemoOracle): the engine's function for the same place, right after the memo's score. Not compiled into a release.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void OracleCheck(SupportPowerDecisionAS decision, WPos pos, int score)
		{
			if (!Info.ScoreMemoOracle)
				return;

			oracleChecked++;
			var engine = decision.GetAttractiveness(pos, player);
			if (engine == score)
				return;

			oracleMismatch++;
			Log.Write("debug", $"AI ({player.ClientIndex}): SUPPORTPOWER-SLICE-02 MISMATCH {decision.OrderName} pos {pos} memo {score} engine {engine} tick {world.WorldTick}");
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void MemoLog()
		{
			if (!memoOn || memo.Queries == 0)
				return;

			Log.Write("debug", $"AI ({player.ClientIndex}): SUPPORTPOWER-SLICE-02 memo computed {memo.Computed} reused {memo.Reused} queries {memo.Queries} " +
				$"oracle {oracleChecked} mismatch {oracleMismatch} tick {world.WorldTick}");
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void ScanLog(SupportPowerInstance sp, Running run, bool found)
		{
			Log.Write("debug", $"AI ({player.ClientIndex}): SUPPORTPOWER-SLICE-01 scan {sp.Info.OrderName} candidates {run.Scan.Count} ticks {world.WorldTick - run.Scan.StartTick} " +
				$"best {run.Scan.BestScore} found {(found ? 1 : 0)} tick {world.WorldTick}");
		}
	}
}
