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

using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Fransbot.Traits
{
	// S23 ruling item 8: the decisions of a capture transport run that had no test, taken out of FransTransportCommanderBotModule as pure rules. The module calls
	// these; the rules hold no world state, so they are tested without a world (FransTransportRunRulesTest).

	public enum TransportLegRelease { Skip, LeaseOnly, LeaseAndEntry }

	/// <summary>The craft of a mission is gone. A run ends as a whole and at once: every engineer's entry and ride lease is released (EndRunMission).</summary>
	public static class TransportLossRules
	{
		public const BotMissionAttemptState EndState = BotMissionAttemptState.Failed;
		public const string LostMoving = "transport_lost_moving";
		public const string LostAtDrop = "transport_lost_at_drop";
		public const string LostRetreating = "transport_lost_retreating";
		public const string NoRetreat = "retreat_not_possible";

		/// <summary>Whether an ending run may release a leg's entry and ride lease: only while the engineer's entry still points at THIS run. No entry
		/// (already handed back and released) or an entry of a newer run = not this run's, so a late cleanup of an old run never frees a newer run's lease.</summary>
		public static bool OwnsLeg(bool hasEntry, bool entryIsThisRun) => hasEntry && entryIsThisRun;

		/// <summary>What an ending run does with one leg. Entry is this run = end the lease and remove the entry. Entry of another (newer) run = touch nothing.
		/// No entry = end the lease only: a lead-only removal may have left this run's ride lease held, and a newer run would have an entry.</summary>
		public static TransportLegRelease LegReleaseFor(bool hasEntry, bool entryIsThisRun) =>
			!hasEntry ? TransportLegRelease.LeaseOnly : entryIsThisRun ? TransportLegRelease.LeaseAndEntry : TransportLegRelease.Skip;

		/// <summary>Whether a retreat has anyone to carry: a run counts every engineer aboard, a non-run mission only its one passenger.</summary>
		public static bool SomeoneAboard(bool isRun, bool leadLoaded, bool anyRunPassengerLoaded) => isRun ? anyRunPassengerLoaded : leadLoaded;
	}

	/// <summary>Cargo reservation: one owner per craft. The first owner keeps it; asking again as the owner is true; only the owner releases it.</summary>
	public static class TransportReservationRules
	{
		public static bool TryReserve<TCraft, TOwner>(Dictionary<TCraft, TOwner> reservations, TCraft craft, TOwner owner)
			where TCraft : class where TOwner : class
		{
			if (craft == null || owner == null)
				return false;

			if (reservations.TryGetValue(craft, out var current))
				return EqualityComparer<TOwner>.Default.Equals(current, owner);

			reservations[craft] = owner;
			return true;
		}

		/// <summary>True when the reservation was the owner's and is now removed. Another owner's reservation is never touched.</summary>
		public static bool Release<TCraft, TOwner>(Dictionary<TCraft, TOwner> reservations, TCraft craft, TOwner owner)
			where TCraft : class where TOwner : class
		{
			if (craft == null || owner == null)
				return false;

			return reservations.TryGetValue(craft, out var current) && EqualityComparer<TOwner>.Default.Equals(current, owner) && reservations.Remove(craft);
		}
	}

	public enum TransportAbortStep { Refuse, Retreat, Release }

	/// <summary>An owner's abort of a run. Honoured once, only for the current generation of a run that is not already retreating or handing off.
	/// With anyone aboard the craft retreats and unloads at a safe cell; with nobody aboard the run is released at once.</summary>
	public static class TransportAbortRules
	{
		public static TransportAbortStep Decide(bool known, bool isRun, bool alreadyRequested, bool identityMatches, bool retreatingOrHandoff, bool anyLoaded)
		{
			if (!known || !isRun || alreadyRequested || !identityMatches || retreatingOrHandoff)
				return TransportAbortStep.Refuse;

			return anyLoaded ? TransportAbortStep.Retreat : TransportAbortStep.Release;
		}
	}

	public enum TransportUnloadStep { Wait, HoldFire, Order }

	/// <summary>The unload of a run at its drop cell. Not due = wait. Due but the craft cannot unload here (the cell is blocked) or nobody is aboard = wait and ask again
	/// next tick; the mission's own loaded timeout then starts the retreat to another unload cell, so a blocked cell never holds the engineers for ever. Can unload but
	/// the craft is still moving = hold fire and wait. Otherwise one Unload order, and the next one only after the retry interval.</summary>
	public static class TransportUnloadRules
	{
		public static TransportUnloadStep Step(bool due, bool canUnloadNow, bool craftIdle)
		{
			if (!due || !canUnloadNow)
				return TransportUnloadStep.Wait;

			return craftIdle ? TransportUnloadStep.Order : TransportUnloadStep.HoldFire;
		}
	}
}
