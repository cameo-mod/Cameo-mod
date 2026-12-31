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
	public partial class SquadManagerBotModuleCA : INotifyDamage, INotifyAppliedDamage, INotifyKilled
	{
		const int WaveWindow = 600;
		const int WaveCap = WaveBarValueAware.MaxFloor;

		// ATTACK-BAR-LEARNED-01: the largest wave a start-bar episode follows. The floor's episodes stay at WaveCap.
		const int WaveMembers = 48;
		readonly record struct WaveFacts(int Count, long Value, int Doubles);
		readonly record struct WaveMember(uint Id, int Generation);
		readonly WaveMember[] waveRead = new WaveMember[WaveMembers];
		readonly WaveMember[] waveGate = new WaveMember[WaveMembers];
		readonly Dictionary<uint, int> waveLiving = new(WaveMembers);
		readonly LearnEpisodes<WaveFacts> waveProof = new();
		LearnEpisodes<WaveFacts>.Channel waveChannel;
		int waveLiveBinding, waveFrozenBinding, waveGateCount, waveGateSeq, waveSeq;
		long waveClose, waveVisibleCredit;
		bool waveContact;
		SquadCA waveGroup;

		internal static bool FloorDecides(int floor, int tier, int natural, int join, int arrived) =>
			floor > join && floor < tier && natural < floor && arrived == floor && floor <= WaveCap;

		internal static int WaveSurvivalSign(bool contact, int count, int alive, long sent, long visibleCredit, int cap = WaveCap)
		{
			if (!contact || count <= 0 || count > cap || alive < 0 || alive > count || sent <= 0)
				return 0;

			if (alive == 0)
				// Survival only. Visible credit is a lower bound and can veto a wipe vote.
				return visibleCredit >= sent ? 0 : 1;

			return alive * 5 >= count * 4 ? -1 : 0;
		}

		void WaveGate(TeamLeadOrder order, List<PushSyncSeat> seats, int arrived, int threshold)
		{
			waveGateCount = 0;
			if (order.NetLift)
				return; // LEARN-SIGNAL-PRODUCERS-02: the net test dropped the bars, so this launch is no sample of them.

			if (WaveBarLearnedOn)
			{
				WaveStartGate(order, seats, arrived);
				return;
			}

			if (order.AllIn || !Info.SquadLeaseMembership || !TeamLeadPushBarOn ||
				!waveBarGeneration.IsFrozen(order.Seq) || waveFrozenBinding <= 0)
				return;

			waveChannel ??= waveProof.Register(WaveBarValueAware.FloorKnob, 3);
			waveChannel.Observe(true);
			if (seats.Count != 1 || seats[0].Manager != this || seats[0].Committed != arrived ||
				seats[0].Absent != 0 || threshold != waveFrozenBinding || arrived != waveFrozenBinding || WaveMinTierBars().Units <= arrived)
			{
				waveChannel.Reject();
				return;
			}

			waveGateSeq = order.Seq;
			waveGateCount = arrived;
			Array.Copy(waveRead, waveGate, arrived);
		}

		// ATTACK-BAR-LEARNED-01: the gate of a 1v1. One game has one channel: here the start bar, elsewhere the unit floor, so a wave result moves one value only.
		// A launch the bar did not decide is no evidence and is not counted; one it decided but that cannot be measured is rejected (censored).
		void WaveStartGate(TeamLeadOrder order, List<PushSyncSeat> seats, int arrived)
		{
			if (order.AllIn || !Info.SquadLeaseMembership || !TeamLeadPushBarOn || waveStartSeq != order.Seq)
				return;

			waveChannel ??= waveProof.Register(WaveStartBar.Knob, 3);
			waveChannel.Observe(true);
			if (seats.Count != 1 || seats[0].Manager != this || seats[0].Committed != arrived || seats[0].Absent != 0 ||
				arrived <= 0 || arrived > waveRead.Length || !WaveStartBar.NearBar(seats[0].ArrivedValue, WaveMinTierBars().Value))
			{
				waveChannel.Reject();
				return;
			}

			waveGateSeq = order.Seq;
			waveGateCount = arrived;
			Array.Copy(waveRead, waveGate, arrived);
		}

		void WaveDepart(TeamLeadOrder order, SquadCA squad, bool start)
		{
			if (waveGroup != null && (waveGroup == squad || waveSeq == order.Seq))
				WaveFinish(0);

			if (!start || waveGateCount == 0 || order.Seq != waveGateSeq)
				return;

			var count = waveGateCount;
			waveGateCount = 0;
			if (waveGroup != null || squad.Units.Count != count || order.AllIn)
			{
				waveChannel.Reject();
				return;
			}

			long total = 0;
			foreach (var member in squad.Units)
			{
				var a = member.Actor;
				var cost = a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
				if (cost <= 0 || a.Owner != Player || a.IsDead || !a.IsInWorld || Members.ContainerCount(a) != 1 ||
					!Members.Contains(a, squad.Units) || Array.IndexOf(waveGate, new WaveMember(a.ActorID, a.Generation), 0, count) < 0 ||
					!waveLiving.TryAdd(a.ActorID, a.Generation))
				{
					waveLiving.Clear();
					waveChannel.Reject();
					return;
				}

				total += cost;
			}

			// At most one active episode per manager. IDs and generations are copied,
			// never hold a killed actor or follow an owner change.
			waveGroup = squad;
			waveSeq = order.Seq;
			waveClose = (long)World.WorldTick + WaveWindow;
			waveVisibleCredit = 0;
			waveContact = false;
			waveProof.Start(waveSeq, waveChannel, World.WorldTick, waveClose, new WaveFacts(count, total, Members.Doubles));
			Members.Left += WaveLeft;
		}

		void WaveLeft(Actor a)
		{
			if (waveLiving.ContainsKey(a.ActorID))
				WaveFinish(0);
		}

		void WaveFinish(int sign)
		{
			Members.Left -= WaveLeft;
			waveProof.Close(waveSeq, World.WorldTick, sign);
			waveGroup = null;
			waveLiving.Clear();
		}

		void WaveCheck()
		{
			if (IsTraitDisabled || World.IsLoadingGameSave || (waveGroup.TeamPushSeq != waveSeq && waveLiving.Count != 0))
			{
				WaveFinish(0);
				return;
			}

			if (World.WorldTick < waveClose)
				return;

			var ok = waveProof.TryRead(waveSeq, out _, out var facts) && facts.Doubles == Members.Doubles;
			foreach (var entry in waveLiving)
			{
				var a = World.GetActorById(entry.Key);
				if (a == null || a.Owner != Player || a.Generation != entry.Value || !a.IsInWorld ||
					a.IsDead || !Members.Contains(a, waveGroup.Units))
					ok = false;
			}

			var raises = waveChannel.Knob.RaiseCount;
			WaveFinish(ok ? WaveSurvivalSign(waveContact, facts.Count, waveLiving.Count, facts.Value, waveVisibleCredit, waveRead.Length) : 0);
			if (waveChannel.Knob.RaiseCount > raises && CameoTelemetry.Enabled(World))
				Log.Write("debug", $"M9-03 seat={Player.InternalName} tick={World.WorldTick} knob={waveChannel.Knob.Name} reason=wiped visible_credit_permille={1000L * waveVisibleCredit / facts.Value}");
		}

		bool WaveEnemy(Actor actor) => actor != null && !actor.Disposed && actor.CanBeViewedByPlayer(Player) &&
			!DisguiseFools(actor, Player.PlayerActor) &&
			actor.Owner != null && Player.RelationshipWith(actor.Owner) == PlayerRelationship.Enemy;

		void INotifyDamage.Damaged(Actor self, AttackInfo e)
		{
			FightDamaged(self, e);
			if (waveGroup != null && self.Owner == Player && waveLiving.ContainsKey(self.ActorID) && e?.Damage is { Value: > 0 } && WaveEnemy(e.Attacker))
				waveContact = true;
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			FightKilled(self, e);
			if (waveGroup == null || !waveLiving.TryGetValue(self.ActorID, out var gen))
				return;

			if (gen != self.Generation || self.Owner != Player || e?.Damage is not { Value: > 0 } || !WaveEnemy(e.Attacker))
				WaveFinish(0);
			else
				waveLiving.Remove(self.ActorID);
		}

		void INotifyAppliedDamage.AppliedDamage(Actor self, Actor damaged, AttackInfo e)
		{
			tankSneakPlay?.ObserveRaidHit(self, damaged, e);
			FightApplied(self, damaged, e);
			if (waveGroup == null || !waveLiving.ContainsKey(self.ActorID) || e?.Damage is not { Value: > 0 } || !WaveEnemy(damaged))
				return;

			waveContact = true;
			if (e.DamageState == DamageState.Dead)
			{
				var cost = damaged.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
				if (cost <= 0)
					WaveFinish(0);
				else
					waveVisibleCredit += cost;
			}
		}
	}
}
#endif
