#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// ATTACK-NET-PUBLISH-01 part B1 (USER 12-23; Orchestrator rulings 3 and 5; same switch and learned margin as part A). Owner: Fable.
	// Build 4 fed the idle pool into the home guard one unit at a time (G1: 16 local-hit claims and 28 deaths in the guard; G4: 17 and 16), and re-drafted a
	// released guard of 10 units 22 ticks later, before the team lead had looked at it (G1 t8114). Two rules for the local-hit draft, neither for a core building:
	// a released guard whose pool passes the wave bars is offered to the publish first, and a draft is made only when the defence there plus the draft beats the attackers seen.
	// Part B2 (the own-base arbiter and the gathering of a core draft) is a separate patch.
	public static class AttackNetGuardCA
	{
		/// <summary>
		/// The offer still holds the draft: a guard went back to the pool at <paramref name="readySince"/>, no publish pass has run since, and fewer than two
		/// team checks have gone by (the exit: a publish pass that does not come, for example in the republish hold, never keeps the pool from the guard for longer).
		/// </summary>
		public static bool OfferHolds(int now, int readySince, int lastPublishPass, int checkTicks) =>
			readySince >= 0 && lastPublishPass < readySince && now - readySince < 2 * Math.Max(1, checkTicks);

		/// <summary>
		/// The draft that is made. A core building, a blind hit (no attacker seen) and an empty draft keep their number. Otherwise the defence already there plus
		/// the drafted value must beat the attackers by the margin, or nothing is drafted: the units stay in the pool instead of going in one by one.
		/// </summary>
		public static int Draft(int toDraft, bool core, bool blind, long attack, long covered, long draftValue, int marginPermille) =>
			toDraft <= 0 || core || blind || attack <= 0 || AttackNetCA.Beats(Math.Max(0, covered) + Math.Max(0, draftValue), attack, marginPermille) ? toDraft : 0;

		/// <summary>
		/// The order of the rules. A core building keeps its draft. While an offer runs every other draft waits, a blind one too (the blind re-draft of a guard just
		/// released is the case the offer is for). Without an offer the net test decides, and it leaves a blind draft alone.
		/// </summary>
		public static int Decide(int toDraft, bool core, bool offer, bool blind, long attack, long covered, long draftValue, int marginPermille) =>
			core ? toDraft : offer ? 0 : Draft(toDraft, false, blind, attack, covered, draftValue, marginPermille);
	}

	public partial class SquadManagerBotModuleCA
	{
		// The tick of the last guard release (-1 = none) and of the last publish pass that reached the net-fight test.
		int attackNetReleaseTick = -1;
		int attackNetPublishPass = -1;

		/// <summary>Called by ReleaseDefenders for a defender that went back to the idle pool at home. A running offer is not restarted.</summary>
		void AttackNetNoteRelease(int now)
		{
			if (AttackNetOn && !AttackNetGuardCA.OfferHolds(now, attackNetReleaseTick, attackNetPublishPass, Info.TeamLeadCheckTicks))
				attackNetReleaseTick = now;
		}

		/// <summary>Called by the net-fight test: the publish pass has looked at the pool.</summary>
		void AttackNetNotePass(string site, int now)
		{
			if (site == "publish")
				attackNetPublishPass = now;
		}

		/// <summary>A guard was released, the leader's idle pool passes the wave bars, no order is open and the team lead has not looked at it yet.</summary>
		bool AttackNetOfferHolds(int now) =>
			AttackNetGuardCA.OfferHolds(now, attackNetReleaseTick, attackNetPublishPass, Info.TeamLeadCheckTicks)
				&& TeamLeadIsLeader && TeamLeadOpenOrder() == null && !WaveBelowMinimum();

		/// <summary>
		/// The local-hit draft after the net-fight rules. The first <paramref name="toDraft"/> units of <paramref name="pool"/> are the draft (the caller drafts
		/// them in this order); <paramref name="covered"/> is the armed own and allied value already at the scene. The team response squad keeps its own rule.
		/// </summary>
		int AttackNetGuardDraft(Actor friendly, Actor attacker, SquadCA guard, long attack, long covered, List<UnitWposWrapper> pool, int toDraft)
		{
			if (!AttackNetOn || toDraft <= 0)
				return toDraft;

			// GUARD-FAR-ASSET-01: a garrisoned civilian house never calls the local-hit draft.
			if (AttackNetNoCall(friendly))
			{
				AttackNetRow("guard", "civil", toDraft, -1, covered, attack, -1, attacker != null, -1, World.WorldTick);
				return 0;
			}

			if (guard != null && (guard.M13Response || ReferenceEquals(guard, m13ResponseSquad)))
				return toDraft;

			var core = CoreUnderAttackNow || (friendly.Owner == Player && AttackNetKeepsCall(friendly));
			var now = World.WorldTick;
			var offer = !core && AttackNetOfferHolds(now);
			long draftValue = 0;
			for (var i = 0; i < toDraft && i < pool.Count; i++)
				draftValue += UnitValue(pool[i].Actor);

			var margin = TeamLeadRaiderKnob(AttackNetCA.Knob, AttackNetCA.Prior, AttackNetCA.Min, AttackNetCA.Max);
			var made = AttackNetGuardCA.Decide(toDraft, core, offer, attacker == null, attack, covered, draftValue, margin);
			if (made != toDraft)
				AttackNetRow("guard", offer ? "offer" : "held", toDraft, draftValue, covered, attack, -1, attacker != null, margin, now);

			return made;
		}
	}
}
