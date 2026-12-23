#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// DEF-LANES-01 (user 11-28): the lane memory of the planner. P1 = own lanes (damage events only, no world scan). P2 = the team's lanes through
	// TeamBrain (TEAM-HIVEMIND-01): each bot weighs its own and its allies' lanes with the learned ally share. Off (LaneDefences false, the planner
	// off or disabled, or the row def_lanes) = no memory, no budget, no lane placement: every entry point returns before it touches any state.
	public partial class DefenseCoveragePlanner : IBotRespondToAttack, IBotDefenceLaneBudget, IGameSaveTraitData
	{
		AblationLatch ablateLanes;
		AblationLatch ablateLaneTeam;
		DefenseLanes lanes;
		readonly LaneSplit laneSplit = new();
		TeamLaneBoard laneBoard;
		string laneTeamKey;
		TeamLaneBoard.Member laneMember;
		bool skipAllyLane;

		// M3-b S3c (BWM step 6): with DangerFeedLanes on and the owner's writer armed, the hits come from the team's danger feed. The reader keeps
		// its own cursor and applies only its own victims (K2), drained before every read (K3). The attack response then stays idle.
		IBotDangerFeed feed;
		bool feedResolved;
		int feedCursor;
		int feedDropped;
		readonly List<BotDangerEvent> feedBuffer = new();

		// M3-b parity (DEV verify only): the feed's shadow of the lane memory, null outside verify. Every op on the live lanes is mirrored on it.
		DefenseLanes shadowLanes;
		int parityMismatches;

		// The learned knobs (def_lanes.*), re-read once per decay interval. No provider or no stored knob = the yaml prior.
		IBotLearnedKnobs laneKnobs;
		bool laneKnobsResolved;
		int laneKnobTick = int.MinValue;
		int laneBaseBump, laneGainAttack, laneGainStrength, laneDecay, laneShare, laneAllyShare, laneSpread;

		bool LanesArmed => Info.LaneDefences && Info.Enabled && !IsTraitDisabled && !ablateLanes.Off(player, AblationIds.DefLanes);

		// Call RefreshLaneKnobs first: the ally share is a learned knob (prior 0 = own lanes only).
		bool LaneTeamArmed => laneAllyShare > 0 && !ablateLaneTeam.Off(player, AblationIds.DefLanesTeam);

		void RefreshLaneKnobs() => RefreshLaneKnobs(world.WorldTick);

		// The tick is the event's own tick when a drained hit refreshes the knobs (M3-b S3c), the world tick at every read.
		void RefreshLaneKnobs(int tick)
		{
			if (laneKnobTick != int.MinValue && tick - laneKnobTick < Info.LaneDecayIntervalTicks)
				return;

			laneKnobTick = tick;
			if (!laneKnobsResolved)
			{
				laneKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				laneKnobsResolved = true;
			}

			// The bounds are the registry bounds (tools/ai/learnables.yaml, def_lanes.*).
			laneBaseBump = RefineryLearn.Resolve(laneKnobs, "def_lanes.base_bump", Info.LaneBaseBumpPermille, 0, 500);
			laneGainAttack = RefineryLearn.Resolve(laneKnobs, "def_lanes.gain_attack", Info.LaneGainPerAttack, 0, 300);
			laneGainStrength = RefineryLearn.Resolve(laneKnobs, "def_lanes.gain_strength", Info.LaneGainPerStrength, 0, 100);
			laneDecay = RefineryLearn.Resolve(laneKnobs, "def_lanes.decay", Info.LaneDecayPermille, 10, 500);
			laneShare = RefineryLearn.Resolve(laneKnobs, "def_lanes.split", Info.LaneSharePercent, 0, 100);
			laneAllyShare = RefineryLearn.Resolve(laneKnobs, "def_lanes.ally_share", Info.LaneAllySharePercent, 0, 100);
			laneSpread = RefineryLearn.Resolve(laneKnobs, "def_lanes.spread", Info.LaneSpreadPermille, 0, 2000);
			if (LocalSites)
			{
				entryWeight = RefineryLearn.Resolve(laneKnobs, "def_lanes.entry_weight", Info.EntryWeightPercent, 25, 300);
				secondSide = RefineryLearn.Resolve(laneKnobs, "def_lanes.second_side", Info.SecondSidePercent, 0, 100);
				expansionUrgency = RefineryLearn.Resolve(laneKnobs, "def_lanes.expansion_urgency", Info.ExpansionUrgencyPercent, 100, 300);
			}

			if (laneMember != null)
				laneMember.DecayPermille = laneDecay;

			// The team is the ally set at decision time: after an alliance change the memory moves to the board of the new team.
			var teamKey = TeamBrain.TeamKey(world, player);
			if (laneBoard == null || !string.Equals(teamKey, laneTeamKey, StringComparison.Ordinal))
			{
				LeaveLaneBoard();
				laneTeamKey = teamKey;
				laneBoard = TeamBrain.For(world, teamKey).Board<TeamLaneBoard>();
				if (lanes != null)
					JoinLaneBoard();
			}
		}

		// Board membership can lag alliance changes; authorize every read against current relations.
		bool LaneMemberAdmitted(string key) => world.Players.Any(p =>
			string.Equals(p.InternalName, key, StringComparison.Ordinal)
			&& (p == player || (!p.NonCombatant && BotTeam.SameTeam(player, p))));

		// Call RefreshLaneKnobs first. The only place a lane memory is created.
		void EnsureLanes()
		{
			if (lanes != null)
				return;

			lanes = new DefenseLanes(Info.LaneBuckets);
			JoinLaneBoard();
		}

		void JoinLaneBoard()
		{
			var home = player.HomeLocation;
			laneMember = laneBoard.Join(player.InternalName, lanes, home.X, home.Y, laneDecay, Info.LaneDecayIntervalTicks, () => player.WinState == WinState.Lost);
			laneMember.Sync = DrainLaneFeed;
			if (Info.LocalDefenseSites)
			{
				laneMember.LocalEntry = TeamEntry;
				laneMember.MirrorPlacement = lane => shadowLanes?.NotePlaced(lane);
			}
		}

		// M3-b S3c: the feed is armed for this owner: the owner's writer is on (DangerFeed01) and this reader's switch is on. Resolved once.
		bool DangerFeedArmed
		{
			get
			{
				if (!Info.DangerFeedLanes)
					return false;

				if (!feedResolved)
				{
					feedResolved = true;
					feed = TeamBrain.For(world, TeamBrain.TeamKey(world, player)).Board<DangerFeedBoard>();
				}

				return feed.ArmedFor(player);
			}
		}

		// K3: applies every hit the team recorded since the last drain, in delivery order, each at its own tick. Idempotent: a drain with
		// nothing new changes nothing. Called at the top of every read of this reader's lanes, and by the team board before it reads a member.
		void DrainLaneFeed()
		{
			if (!DangerFeedArmed)
				return;

			feedBuffer.Clear();
			feedCursor = feed.ReadSince(feedCursor, feedBuffer, out var dropped);
			feedDropped += dropped;
			foreach (var ev in feedBuffer)
				if (ev.VictimOwner == player)
					ApplyLaneHit(ev);

			if (DangerFeedParity.Verify)
				CheckLaneParity();
		}

		// DEV parity: the live lanes (legacy path) and the shadow (feed path) must hold the same memory after every drain.
		void CheckLaneParity()
		{
			var live = lanes == null ? "none" : SavedLanes.Encode(lanes.Save(laneSplit));
			var shadow = shadowLanes == null ? "none" : SavedLanes.Encode(shadowLanes.Save(laneSplit));
			if (!DangerFeedParity.Check("lanes", world.WorldTick, live, shadow))
				parityMismatches++;
		}

		// DEV parity and the drop check read this: a non-zero value means the ring overran a reader (a parity failure).
		public int LaneFeedDropped => feedDropped;

		// DEV parity: the drains whose live and shadow lanes differed (zero is the gate).
		public int DangerFeedMismatches => parityMismatches;

		// The attack response's lane hit, on the recorded facts (K4): the same gates and maths, at the event's own tick.
		void ApplyLaneHit(BotDangerEvent ev)
		{
			if (!Info.LaneDefences || !LanesArmed)
				return;

			if (!ev.VictimInWorld || !ev.VictimHasPosition || ev.Damage <= 0 || !ev.VictimInfo.HasTraitInfo<BuildingInfo>())
				return;

			if (!ev.AttackerAlive || ev.AttackerOwner == null || player.RelationshipWith(ev.AttackerOwner) != PlayerRelationship.Enemy)
				return;

			// Observed only: the bearing of an attacker the bot can see, else the bearing of the building that was hit.
			var home = player.HomeLocation;
			var seen = ev.AttackerInWorld && ev.AttackerVisibleToVictimOwner;
			if (UseObservation(seen, DangerFeedParity.Verify) && LocalSites)
				ObserveLocal(ev.VictimCell, ev.AttackerCenterCell, ev.Tick);
			var toAttacker = seen ? ev.AttackerCenterCell - home : CVec.Zero;
			var toBuilding = ev.VictimCell - home;
			var bucket = DefenseLanes.OriginBucket(seen, toAttacker.X, toAttacker.Y, toBuilding.X, toBuilding.Y, Info.LaneBuckets);
			if (bucket < 0)
				return;

			RefreshLaneKnobs(ev.Tick);
			DefenseLanes target;
			if (DangerFeedParity.Verify)
				target = shadowLanes ??= new DefenseLanes(Info.LaneBuckets);
			else
			{
				EnsureLanes();
				target = lanes;
			}

			target.Decay(ev.Tick, laneDecay, Info.LaneDecayIntervalTicks);
			target.Hit(bucket, ev.Tick, ev.Damage, laneGainAttack, laneGainStrength, Info.LaneAttackWindowTicks, Info.LaneMaxExtraPermille);
		}

		void IBotRespondToAttack.RespondToAttack(IBot bot, Actor self, AttackInfo e)
		{
			// M3-b S3c: with the feed armed, the hit reaches the lanes through DrainLaneFeed (the writer recorded it); this path stays idle.
			if (!Info.LaneDefences || !LanesArmed || (DangerFeedArmed && !DangerFeedParity.Verify))
				return;

			if (self.Owner != player || !self.IsInWorld || e.Damage.Value <= 0 || !self.Info.HasTraitInfo<BuildingInfo>())
				return;

			var attacker = e.Attacker;
			if (attacker == null || attacker.Disposed || player.RelationshipWith(attacker.Owner) != PlayerRelationship.Enemy)
				return;

			// Observed only: the bearing of an attacker the bot can see, else the bearing of the building that was hit.
			var home = player.HomeLocation;
			var seen = attacker.IsInWorld && attacker.CanBeViewedByPlayer(player);
			if (UseObservation(seen, false) && LocalSites)
				ObserveLocal(self.Location, world.Map.CellContaining(attacker.CenterPosition), world.WorldTick);
			var toAttacker = seen ? world.Map.CellContaining(attacker.CenterPosition) - home : CVec.Zero;
			var toBuilding = self.Location - home;
			var bucket = DefenseLanes.OriginBucket(seen, toAttacker.X, toAttacker.Y, toBuilding.X, toBuilding.Y, Info.LaneBuckets);
			if (bucket < 0)
				return;

			RefreshLaneKnobs();
			EnsureLanes();
			var tick = world.WorldTick;
			lanes.Decay(tick, laneDecay, Info.LaneDecayIntervalTicks);
			lanes.Hit(bucket, tick, e.Damage.Value, laneGainAttack, laneGainStrength, Info.LaneAttackWindowTicks, Info.LaneMaxExtraPermille);
		}

		int IBotDefenceLaneBudget.ExtraDefencePermille
		{
			get
			{
				if (!Info.LaneDefences || !LanesArmed)
					return 0;

				DrainLaneFeed();
				RefreshLaneKnobs();
				var tick = world.WorldTick;
				var ownTotal = 0;
				if (lanes != null)
				{
					lanes.Decay(tick, laneDecay, Info.LaneDecayIntervalTicks);
					shadowLanes?.Decay(tick, laneDecay, Info.LaneDecayIntervalTicks);
					ownTotal = lanes.Total();
				}

				var allyTotal = 0;
				if (LaneTeamArmed)
				{
					laneBoard.SyncMembers(LaneMemberAdmitted);
					laneBoard.Decay(tick, LaneMemberAdmitted);
					allyTotal = laneBoard.MaxAllyTotal(player.InternalName, LaneMemberAdmitted);
				}

				laneSplit.Observe(ownTotal > 0 || allyTotal > 0);
				var own = DefenseLanes.ExtraPermille(ownTotal, laneBaseBump, Info.LaneMaxExtraPermille);
				if (allyTotal <= 0)
					return own;

				var ally = DefenseLanes.ExtraPermille(allyTotal, laneBaseBump, Info.LaneMaxExtraPermille);
				return DefenseLanes.TeamExtra(own, ally, laneAllyShare, Info.LaneMaxExtraPermille);
			}
		}

		/// <summary>
		/// Layer 2: the lane the next defence goes to, or -1 for a coverage placement. <paramref name="ally"/> is the team member whose base the
		/// lane belongs to (null = our own). <paramref name="hot"/> = some lane of ours or of an ally holds weight (an episode is running).
		/// </summary>
		int PickLane(out TeamLaneBoard.Member ally, out bool hot)
		{
			ally = null;
			hot = false;
			if (!Info.LaneDefences || !LanesArmed)
				return -1;

			DrainLaneFeed();
			RefreshLaneKnobs();
			var tick = world.WorldTick;
			var lane = -1;
			var ownWeight = 0;
			if (lanes != null)
			{
				lanes.Decay(tick, laneDecay, Info.LaneDecayIntervalTicks);
				shadowLanes?.Decay(tick, laneDecay, Info.LaneDecayIntervalTicks);
				lane = lanes.Heaviest();
				ownWeight = lane >= 0 ? lanes.Weight(lane) : 0;
			}

			// P2: an ally's lane that outweighs our own after the ally share takes the placement, at the ally's base. The ally's lanes count by
			// their effective weight (the team spread), so the defences already placed there send the next helper to another lane.
			var allyHot = false;
			if (LaneTeamArmed)
			{
				laneBoard.SyncMembers(LaneMemberAdmitted);
				laneBoard.Decay(tick, LaneMemberAdmitted);
				if (laneBoard.HeaviestAlly(player.InternalName, laneSpread, out var member, out var allyLane, out var allyWeight, LaneMemberAdmitted))
				{
					allyHot = true;
					if (!skipAllyLane && DefenseLanes.AllyLaneWins(ownWeight, allyWeight, laneAllyShare))
					{
						ally = member;
						lane = allyLane;
					}
				}
			}

			hot = ownWeight > 0 || allyHot;
			laneSplit.Observe(hot);
			if (lane < 0 || !laneSplit.LaneTurn(laneShare))
			{
				ally = null;
				return -1;
			}

			return lane;
		}

		void LeaveLaneBoard()
		{
			if (laneMember != null)
				laneBoard?.Leave(player.InternalName);

			laneMember = null;
		}

		// Save/load (the TEAM-EXPAND pattern): each bot saves its own memory; the team board is rebuilt as the members restore.
		List<MiniYamlNode> IGameSaveTraitData.IssueTraitData(Actor self)
		{
			DrainLaneFeed();
			if (lanes == null || !LanesArmed)
				return null;

			var result = new List<MiniYamlNode> { new MiniYamlNode(SavedLanes.SaveKey, SavedLanes.Encode(lanes.Save(laneSplit))) };
			if (LocalSites)
				result.Add(new MiniYamlNode(LocalSaveKey, SaveLocal()));
			return result;
		}

		void IGameSaveTraitData.ResolveTraitData(Actor self, MiniYaml data)
		{
			if (world.IsReplay || !LanesArmed || data.NodeWithKeyOrDefault(SavedLanes.SaveKey) is not MiniYamlNode node)
				return;

			// A damaged, other-version or other-shape text restores nothing: the bot starts with no lane memory.
			var state = SavedLanes.Decode(node.Value.Value);
			if (state == null || state.Weight.Length != Math.Max(1, Info.LaneBuckets))
				return;

			RefreshLaneKnobs();
			EnsureLanes();
			lanes.Restore(state, laneSplit);
			if (LocalSites && data.NodeWithKeyOrDefault(LocalSaveKey) is MiniYamlNode local)
				RestoreLocal(local.Value.Value);
			if (DangerFeedParity.Verify)
			{
				shadowLanes ??= new DefenseLanes(Info.LaneBuckets);
				shadowLanes.Restore(state, laneSplit);
			}
		}
	}
}
