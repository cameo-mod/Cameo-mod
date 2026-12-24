#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// SIG-FIGHT-01 (DEV only: this file does not exist in an official build). The outcome signal of the engage line (army.engage_line_permille, rank 101): what a wave that the
	// line let go traded. Observation only: own members by id and generation, own losses by unit cost, enemy losses only when a member's own hit kills a unit this player can view.
	// Nothing here writes an order or a field the team leader reads.
	// Credit rule (Orchestrator 2026-12-22): a wave credits the line only when the line decided it, that is the wave passed the line in force and would not have passed a line
	// half again as high. A wave the line did not decide is no evidence and is not counted. A decided wave that cannot be measured is censored and counted.
	// A wave that flees, breaks off or is killed from out of sight is a finished sample (Orchestrator 2026-12-22): leaving losing waves out would teach the line from good attacks
	// only. Only an unknown end is censored: seat off or a save load, a member that is not the one that left, a failed end check, a team wave, a failed start.
	// Sign (the counting core of M9_03_TEAM_EPISODE_AUDIT 9fec1078): own value lost above the confirmed enemy value killed = the line was too low (raise); below = lower.
	// The wave id is the team order's seq, the same id the attack_bar row carries, so a wave that also credits a bar knob can be told apart from an independent sample.
	public partial class SquadManagerBotModuleCA : IBotDecisionFinalRows
	{
		/// <summary>
		/// The hold. True = the signal is measured and written to the DEV rows (fight_credit, the M9-03 end row) but NOT handed to the exposure record, so no fitter can step the key.
		/// It is set to false only by a reviewed patch, after the council has ruled on sign, attribution, event floor and censor rule from rows seen in games.
		/// </summary>
		internal static readonly bool FightSignalHeld = true;

		/// <summary>A wave decided by the line would not have passed a line this much higher (permille of the line in force). A proposal until the first rows exist.</summary>
		internal const int FightNearPermille = 1500;

		const int FightMembers = 48;
		readonly Dictionary<uint, (int Generation, int Cost)> fightLiving = new(FightMembers);
		readonly LearnEpisodes<WaveFacts> fightProof = new();
		readonly List<LearnSignal> fightHeld = new(1);
		LearnEpisodes<WaveFacts>.Channel fightChannel;
		int fightAcceptSeq = -1, fightAcceptLine, fightGateSeq = -1, fightSeq, fightLine;
		long fightAcceptEnemy, fightClose, fightSent, fightLost, fightKilled, fightEnemy;
		bool fightContact;
		SquadCA fightGroup;

		/// <summary>The line decided: it acted (a line, an observed enemy), the own value passed it, and it would not have passed the higher line.</summary>
		internal static bool FightLineDecided(long own, long enemy, int line) =>
			line > 0 && enemy > 0 && EngageQuote.Engage(own, enemy, line) && !EngageQuote.Engage(own, enemy, (int)((long)line * FightNearPermille / 1000));

		/// <summary>+1 = raise the line (the wave lost more value than it killed), -1 = lower it, 0 = no vote (no contact, an even trade, or numbers that cannot be).</summary>
		internal static int FightTradeSign(bool contact, long sent, long lost, long killed)
		{
			if (!contact || sent <= 0 || lost < 0 || killed < 0 || lost > sent)
				return 0;

			return lost > killed ? 1 : lost < killed ? -1 : 0;
		}

		/// <summary>Called by the engage test with what it read. The last test before the push counts; a later test the line did not decide clears the mark.</summary>
		void FightAccept(TeamLeadOrder order, long own, long enemy, int line)
		{
			if (FightLineDecided(own, enemy, line))
			{
				fightAcceptSeq = order.Seq;
				fightAcceptEnemy = enemy;
				fightAcceptLine = line;
			}
			else if (fightAcceptSeq == order.Seq)
				fightAcceptSeq = -1;
		}

		/// <summary>The push decision. Only the seat's own single-seat wave is measured in this version; a team wave the line decided is censored.</summary>
		void FightGate(TeamLeadOrder order, List<PushSyncSeat> seats, int arrived, long value)
		{
			fightGateSeq = -1;
			if (order.AllIn || order.Seq != fightAcceptSeq)
				return;

			// What stands at the rally now is what leaves: the line must still have decided for it.
			fightAcceptSeq = -1;
			if (!FightLineDecided(value, fightAcceptEnemy, fightAcceptLine))
				return;

			fightChannel ??= fightProof.Register(EngageQuote.LineKnob, 3);
			fightChannel.Observe(true);
			fightEnemy = fightAcceptEnemy;
			fightLine = fightAcceptLine;
			if (seats.Count != 1 || seats[0].Manager != this || seats[0].Committed != arrived || seats[0].Absent != 0 || arrived <= 0 || arrived > FightMembers)
			{
				fightChannel.Reject();
				FightRow(order.Seq, "censored", "gate", 0, value, 0, 0);
				return;
			}

			fightGateSeq = order.Seq;
		}

		void FightDepart(TeamLeadOrder order, SquadCA squad, bool start)
		{
			if (fightGroup != null && (fightGroup == squad || fightSeq == order.Seq))
			{
				// A second group of this seat starting on the same order: the wave was not one group, so its start was not recorded whole. Anything else broke the wave off.
				if (start && fightGroup != squad)
					FightFinish(0, "depart", false);
				else
					FightFinish(FightTrade(), "order");
			}

			if (!start || order.Seq != fightGateSeq)
				return;

			fightGateSeq = -1;
			if (fightGroup != null || order.AllIn || squad.Units.Count == 0 || squad.Units.Count > FightMembers)
			{
				fightChannel.Reject();
				FightRow(order.Seq, "censored", "depart", 0, 0, 0, 0);
				return;
			}

			long total = 0;
			foreach (var member in squad.Units)
			{
				var a = member.Actor;
				var cost = a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
				if (cost <= 0 || a.Owner != Player || a.IsDead || !a.IsInWorld || Members.ContainerCount(a) != 1 ||
					!Members.Contains(a, squad.Units) || !fightLiving.TryAdd(a.ActorID, (a.Generation, cost)))
				{
					fightLiving.Clear();
					fightChannel.Reject();
					FightRow(order.Seq, "censored", "depart", 0, total, 0, 0);
					return;
				}

				total += cost;
			}

			// At most one open fight per manager. Ids, generations and costs are copied; no actor is held.
			fightGroup = squad;
			fightSeq = order.Seq;
			fightClose = (long)World.WorldTick + WaveWindow;
			fightSent = total;
			fightLost = 0;
			fightKilled = 0;
			fightContact = false;
			fightProof.Start(fightSeq, fightChannel, World.WorldTick, fightClose, new WaveFacts(squad.Units.Count, total, Members.Doubles));
			Members.Left += FightLeft;
		}

		void FightLeft(Actor a)
		{
			// A member left the group (the wave fled, was dismissed or split): the fight is over and its trade so far is the sample.
			if (fightLiving.ContainsKey(a.ActorID))
				FightFinish(FightTrade(), "left");
		}

		int FightTrade() => FightTradeSign(fightContact, fightSent, fightLost, fightKilled);

		/// <summary>
		/// end = how the fight ended: window, wiped, left, order (the wave broke off or got a new order): finished samples; seat, member, check: unknown ends, censored.
		/// The row's reason is the vote (raise, lower), or even, no_contact, or censored. Censored rows keep lost and killed up to that point, so the share of
		/// censored waves can be reported per outcome.
		/// </summary>
		void FightFinish(int sign, string end, bool known = true)
		{
			Members.Left -= FightLeft;
			if (!known)
				sign = 0;

			fightProof.Close(fightSeq, World.WorldTick, sign);
			var reason = !known ? "censored" : sign > 0 ? "raise" : sign < 0 ? "lower" : fightContact ? "even" : "no_contact";
			FightRow(fightSeq, reason, end, sign, fightSent, fightLost, fightKilled, (int)(World.WorldTick - (fightClose - WaveWindow)));
			fightGroup = null;
			fightLiving.Clear();
		}

		/// <summary>Every world tick while a fight is open: a few field reads until the window ends or no member lives.</summary>
		void FightCheck()
		{
			if (IsTraitDisabled || World.IsLoadingGameSave)
			{
				FightFinish(0, "seat", false);
				return;
			}

			// The group got another order while members live: the wave broke off; its trade so far is the sample.
			if (fightGroup.TeamPushSeq != fightSeq && fightLiving.Count != 0)
			{
				FightFinish(FightTrade(), "order");
				return;
			}

			if (World.WorldTick < fightClose && fightLiving.Count != 0)
				return;

			var ok = fightProof.TryRead(fightSeq, out _, out var facts) && facts.Doubles == Members.Doubles;
			foreach (var entry in fightLiving)
			{
				var a = World.GetActorById(entry.Key);
				if (a == null || a.Owner != Player || a.Generation != entry.Value.Generation || !a.IsInWorld ||
					a.IsDead || !Members.Contains(a, fightGroup.Units))
					ok = false;
			}

			if (ok)
				FightFinish(FightTrade(), fightLiving.Count == 0 ? "wiped" : "window");
			else
				FightFinish(0, "check", false);
		}

		void FightDamaged(Actor self, AttackInfo e)
		{
			if (fightGroup != null && self.Owner == Player && fightLiving.ContainsKey(self.ActorID) && e?.Damage is { Value: > 0 } && WaveEnemy(e.Attacker))
				fightContact = true;
		}

		void FightKilled(Actor self, AttackInfo e)
		{
			if (fightGroup == null || !fightLiving.TryGetValue(self.ActorID, out var life))
				return;

			// Not the member that left (another generation, another owner) or a death with no damage: an unknown end.
			if (life.Generation != self.Generation || self.Owner != Player || e?.Damage is not { Value: > 0 })
			{
				FightFinish(0, "member", false);
				return;
			}

			// A loss to an enemy counts, seen or not (relationship only, no sight is read): a wave killed from out of sight is a losing wave, not an unknown one.
			// Any other killer (the world, own or allied fire) is no fight: the member is gone, with no contact and no loss.
			if (FireEnemyHit(e))
			{
				fightContact = true;
				fightLost += life.Cost;
			}

			fightLiving.Remove(self.ActorID);
		}

		void FightApplied(Actor self, Actor damaged, AttackInfo e)
		{
			if (fightGroup == null || !fightLiving.ContainsKey(self.ActorID) || e?.Damage is not { Value: > 0 } || !WaveEnemy(damaged))
				return;

			fightContact = true;
			if (e.DamageState == DamageState.Dead)
				fightKilled += Math.Max(0, damaged.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0);
		}

		/// <summary>Game end (called from CollectLearnSignals): the M9-03 end row always; the signal itself only when the hold is lifted.</summary>
		void FightCollect(in LearnGameEnd end, ICollection<LearnSignal> into)
		{
			if (fightChannel == null)
				return;

			fightHeld.Clear();
			ICollection<LearnSignal> target = FightSignalHeld ? fightHeld : into;
			fightProof.Collect(end, target, CameoTelemetry.Enabled(World) ? Player.InternalName : null);
		}

		/// <summary>
		/// A fight still open when the game ends is counted as censored by the episode book; this is its row. Written here, inside the sink's finish step, because the
		/// game-end collect runs after the log is closed.
		/// </summary>
		void IBotDecisionFinalRows.WriteFinalRows(IBotDecisionSink sink, int tick)
		{
			if (IsTraitDisabled || fightGroup == null || sink?.Enabled != true)
				return;

			sink.Commit(FightLine(fightSeq, "censored", "game_over", 0, fightSent, fightLost, fightKilled, (int)(World.WorldTick - (fightClose - WaveWindow))));
		}

		/// <summary>
		/// Decision row (topic fight_credit): one per decided wave, at its end or where it was censored. seq is the team order's, as in attack_bar. end = how it ended;
		/// age = ticks since the wave left (0 for a wave censored before it left).
		/// </summary>
		void FightRow(int seq, string reason, string end, int sign, long sent, long lost, long killed, int age = 0)
		{
			if (DecisionLogOn)
				decisionHub.Decisions.Commit(FightLine(seq, reason, end, sign, sent, lost, killed, age));
		}

		BotDecisionLine FightLine(int seq, string reason, string end, int sign, long sent, long lost, long killed, int age) =>
			BotDecisionLine.Begin("decision", World.WorldTick, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "fight_credit")
				.Str("reason", reason)
				.Str("end", end)
				.Int("seq", seq)
				.Int("sign", sign)
				.Long("sent", sent)
				.Long("lost", lost)
				.Long("killed", killed)
				.Long("enemy_seen", fightEnemy)
				.Int("line", fightLine)
				.Int("age", age)
				.Bool("held", FightSignalHeld);
	}
}
#endif
