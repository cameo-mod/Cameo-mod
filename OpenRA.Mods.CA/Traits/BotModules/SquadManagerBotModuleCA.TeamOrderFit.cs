#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// TEAM-ORDER-FIT-01 (Orchestrator 12-25: "team order that cannot gather: shrink it or change its target instead of waiting for max_age / no_progress"). Owner: Workhorse.
	// 12-bot game d83f02a3: the net-fight test compared the one gathered blob with the armies of all six enemies together (t22310: 61 units / 36,892 against 107,706), so
	// four rally orders waited 3,000 ticks and were cancelled; one attack order stood at its rally from t27063 to t36663 below the engage line of one target.
	// The order keeps every bar: the wave minimum, the engage line and the net-fight margin. No order is issued here; the push goes through the existing path.
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("TEAM-ORDER-FIT-01 (release switch; the DEV row is team_order_fit_01; needs the team leader). On: the net-fight test compares the blob with the army of the",
			"enemy seat the team attacks and its allies seen at the target, not with all enemies together; a push held below the engage line looks for a known enemy",
			"building the arrived blob beats; a push",
			"that waits for units that do not come goes with the wave minimum; an order that fits no known target ends early.")]
		public readonly bool TeamOrderFit = false;

		[Desc("TEAM-ORDER-FIT-01: ticks without a new best arrived value after which a held push no longer waits for the units on the way. A budget, not a learned value.")]
		public readonly int TeamOrderFitStallTicks = 750;

		[Desc("TEAM-ORDER-FIT-01: known enemy buildings tested per team check while the push is held. A work budget.")]
		public readonly int TeamOrderFitPerCheck = 2;
	}

	public static partial class AblationIds
	{
		public const string TeamOrderFit01 = "team_order_fit_01";
	}

	public partial class SquadManagerBotModuleCA
	{
		readonly TeamOrderFitCA.Track teamPickFit = new();
		AblationLatch ablateTeamOrderFit;

		internal bool TeamOrderFitOn => TeamLeadOn && Info.TeamOrderFit && !ablateTeamOrderFit.Off(Player, AblationIds.TeamOrderFit01);

		/// <summary>
		/// The enemy seat the net-fight test reads: the owner of the picked target when it is known, else the team's finish focus (an order goes there), else the main target.
		/// Off: the main target.
		/// </summary>
		Player TeamOrderFitSeat(Player main, uint targetId) => TeamOrderFitOn ? TeamOrderFitOwner(targetId) ?? TeamLeadFocusPlayer() ?? main : main;

		/// <summary>The living enemy seat that owns the target as this bot sees or remembers it; null = no actor, not known, or no enemy seat.</summary>
		Player TeamOrderFitOwner(uint targetId)
		{
			if (targetId == 0)
				return null;

			var owner = World.GetActorById(targetId) is { IsDead: false, IsInWorld: true } actor && actor.CanBeViewedByPlayer(Player)
				? actor.Owner
				: Player.FrozenActorLayer?.FromID(targetId)?.Owner;

			return owner != null && TeamLeadFocusEnemy(owner) ? owner : null;
		}

		/// <summary>The enemy army at a picked target (<see cref="TeamOrderFitCA.SeatEnemy"/>). No target yet: the seat's army alone, and the test is asked again after the pick.</summary>
		long TeamOrderFitEnemy(long seatArmy, Player seat, WPos? at, long total) => at is WPos target
			? TeamOrderFitCA.SeatEnemy(seatArmy, TeamOrderFitOthers(target, seat), TeamLeadObservedEnemyAt(target), total)
			: TeamOrderFitCA.SeatEnemy(seatArmy, 0, 0, total);

		/// <summary>The armed troops of the other enemy seats this bot sees now at the target, in the circle of the engage line. Defences are in the observed number already.</summary>
		long TeamOrderFitOthers(WPos target, Player seat)
		{
			long others = 0;
			foreach (var a in World.FindActorsInCircle(target, WDist.FromCells(System.Math.Clamp(Info.TeamLeadEngageScanCells, 2, 30))))
				if (!a.IsDead && a.IsInWorld && a.CanBeViewedByPlayer(Player) && a.Owner != null && a.Owner != seat
					&& !DisguiseFools(a, Player.PlayerActor)
					&& Player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy && a.Info.HasTraitInfo<AttackBaseInfo>() && !SeenIsDefence(a))
					others += a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;

			return others;
		}

		/// <summary>
		/// The net-fight test again, now that the target of an attack order is picked: the same verdict and the same unknown-enemy hold (<paramref name="holdStart"/> is its clock
		/// before this pass). A blob that does not beat the enemy there tries a few known enemy buildings per pass. False = no order to this target now.
		/// </summary>
		bool TeamOrderFitPicked(long value, bool attack, bool allIn, int holdStart, int now, ref WPos target, ref uint targetId)
		{
			if (!attack || allIn || !TeamOrderFitOn || !AttackNetOn || teamLeadTeam == null)
				return true;

			var margin = TeamLeadRaiderKnob(AttackNetCA.Knob, AttackNetCA.Prior, AttackNetCA.Min, AttackNetCA.Max);
			var estimate = AttackNetEnemy(now, out var enemy, out var seen, out var fresh, target, targetId);
			var beats = AttackNetCA.Known(fresh, enemy) && AttackNetCA.Beats(value, enemy, margin);
			var verdict = AttackNetCA.Judge(false, estimate, fresh, beats, true, AttackNetCA.HoldOpen(now, holdStart, Info.AttackNetHoldTicks));
			if (verdict is AttackNetCA.Verdict.Bars or AttackNetCA.Verdict.Lift)
			{
				teamPickFit.Reset();
				return true;
			}

			TeamOrderFitOffers(teamPickFit, AggTeamHomePos());
			for (var i = 0; i < Info.TeamOrderFitPerCheck && !teamPickFit.NeedsOffers; i++)
			{
				var offer = teamPickFit.Next();
				if (offer.Id == targetId || TargetKnowledgeRules.OrderTargetGone(ArmyOrderTargetKnowledge(offer.Id)))
					continue;

				AttackNetEnemy(now, out var there, out _, out var freshThere, offer.Pos, offer.Id);
				if (!AttackNetCA.Known(freshThere, there) || !AttackNetCA.Beats(value, there, margin))
					continue;

				DiagnosticTeamEvent("team_refit", "seq=-1 from=" + targetId + " target=" + offer.Id + " enemy_seat=" + offer.Seat + " arrived=-1/" + value
					+ " enemy=" + there + " was=" + enemy + " margin=" + margin + " rounds=" + teamPickFit.Rounds);
				target = offer.Pos;
				targetId = offer.Id;
				teamPickFit.Reset();
				return true;
			}

			teamPickFit.EndCheck();
			teamLeadTeam.NetHoldStart = verdict == AttackNetCA.Verdict.Hold && holdStart < 0 ? now : holdStart;
			AttackNetRow("pick", verdict.ToString().ToLowerInvariant(), -1, value, -1, enemy, seen, fresh, margin, now);
			return false;
		}

		/// <summary>A publish that found no target its blob beats: the rally order still goes out when it is due, as after a held test, so the army gathers meanwhile.</summary>
		bool TeamOrderFitRally(TeamLeadTeam team, int units, long value, int waveMinUnits, long waveMinValue, int now) => TeamLeadFallbackPublishOn
			&& TeamLeadCA.FallbackPublish(BlobLaunch01CA.TicksSinceOrder(now, team.LastOrderTick, initialAttackDelay), Info.TeamLeadFallbackTicks, units,
				Info.TeamLeadJoinMinUnits) == TeamLeadCA.PublishWhy.Gather
			&& (!TeamLeadJoinMergeOn || TeamLeadCA.RallyFloorPassed(units, value, BlobLaunch01CA.MinUnits(waveMinUnits, units), waveMinValue));

		/// <summary>A new round of offers when the last one is used up: at most two known buildings of every enemy seat.</summary>
		void TeamOrderFitOffers(TeamOrderFitCA.Track fit, WPos from)
		{
			if (!fit.NeedsOffers)
				return;

			foreach (var known in TeamLeadFocusKnown().OrderBy(k => k.Key.PlayerActor.ActorID))
				TeamOrderFitCA.AddOffers(fit.Offers, (int)known.Key.PlayerActor.ActorID, known.Value, from);
		}

		/// <summary>The unit bar of the held push (<see cref="TeamOrderFitCA.NeedUnits"/>).</summary>
		int TeamOrderFitNeed(TeamLeadOrder order, int needUnits, int waveMinUnits, int now)
		{
			if (!TeamOrderFitOn || needUnits <= waveMinUnits || !TeamOrderFitCA.Stalled(now, order.PushBarSince, order.ProgressTick, Info.TeamOrderFitStallTicks))
				return needUnits;

			if (!order.Fit.ShrinkLogged)
			{
				order.Fit.ShrinkLogged = true;
				DiagnosticTeamEvent("team_shrink", "seq=" + order.Seq + " bar=" + needUnits + ">" + waveMinUnits + " arrived=" + order.ArrivedTotals().Units
					+ " committed=" + order.CommittedTotals().Units + " age=" + (now - order.IssueTick));
			}

			return TeamOrderFitCA.NeedUnits(needUnits, waveMinUnits, true);
		}

		/// <summary>
		/// The held push whose arrived blob is a wave but stays below the engage line at its target: test a few known enemy buildings per team check and aim the order at the
		/// first one the blob beats by the same line. Fog-honest: buildings the bot sees or remembers, and the same enemy reading as the engage line itself.
		/// </summary>
		void TeamOrderFitAim(TeamLeadTeam team, TeamLeadOrder order, int now)
		{
			if (!TeamOrderFitOn || !TeamLeadEngageLineOn || !order.Extending || order.Pushed || order.GatherOnly || order.AllIn || order.Pincer)
				return;

			var line = TeamLeadEngageLinePermille();
			var (units, value) = order.ArrivedTotals();
			var (minUnits, minValue) = WaveMinBars();
			if (line <= 0 || !TeamLeadCA.PushBarPassed(units, value, Info.TeamLeadJoinMinUnits, minUnits, minValue))
				return;

			var fit = order.Fit;
			if (EngageQuote.Engage(value, TeamLeadObservedEnemyAt(order.Target), line))
			{
				fit.Reset();
				return;
			}

			TeamOrderFitOffers(fit, order.Rally);
			for (var i = 0; i < Info.TeamOrderFitPerCheck && !fit.NeedsOffers; i++)
			{
				var offer = fit.Next();
				if (offer.Id == order.TargetActorId || TargetKnowledgeRules.OrderTargetGone(ArmyOrderTargetKnowledge(offer.Id)))
					continue;

				var enemy = TeamLeadObservedEnemyAt(offer.Pos);
				if (!EngageQuote.Engage(value, enemy, line))
					continue;

				DiagnosticTeamEvent("team_refit", "seq=" + order.Seq + " from=" + order.TargetActorId + " target=" + offer.Id + " enemy_seat=" + offer.Seat + " arrived=" + units + "/" + value
					+ " enemy=" + enemy + " line=" + line + " rounds=" + fit.Rounds + " age=" + (now - order.IssueTick));
				order.Retarget(offer.Pos, offer.Id);
				team.NoteTarget(offer.Pos, now);
				fit.Reset();
				return;
			}

			fit.EndCheck();
		}

		/// <summary>No known target fits the arrived blob and nobody else is coming: the leader ends the order (cancel reason no_fit) instead of holding the army for the gather cap.</summary>
		bool TeamOrderFitGivesUp(TeamLeadOrder order, int now) => TeamOrderFitOn && !order.GatherOnly && !order.AllIn
			&& TeamOrderFitCA.GivesUp(now, order.PushBarSince, order.ProgressTick, order.Fit.Rounds, Info.TeamLeadPushBarMaxTicks, Info.TeamOrderFitStallTicks);
	}
}
