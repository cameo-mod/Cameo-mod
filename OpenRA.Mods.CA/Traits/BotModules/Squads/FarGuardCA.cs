#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>HARV-HIT-FAR-GUARD-01 part B: the pure decisions of the far guard's answer to a hit harvester or refinery.</summary>
	public static class FarGuardCA
	{
		public const string AttackerUnseen = "attacker_unseen";
		public const string Covered = "covered";
		public const string CoreAttack = "core_attack";
		public const string DetachmentOut = "detachment_out";
		public const string GuardBusy = "guard_busy";
		public const string GuardNear = "guard_near";
		public const string NoGuard = "no_guard";
		public const string NoneInTime = "none_in_time";
		public const string Quiet = "quiet";
		public const string Deadline = "deadline";
		public const string GuardEscort = "guard_escort";
		public const string GuardGathers = "guard_gathers";
		public const string GuardComes = "guard_comes";
		public const string GuardFights = "guard_fights";
		public const string LowerValue = "lower_value";
		public const string NoneFree = "none_free";
		public const string TooWeak = "too_weak";
		public const string RestTooWeak = "rest_too_weak";
		public const string AssetLost = "asset_lost";

		/// <summary>The first reason the guard sends nobody; null = the missing part is picked from the guard.</summary>
		public static string Blocker(bool attackerSeen, long missing, bool coreUnderAttack, bool detachmentOut, bool guardOnOtherAsset, bool guardFar)
		{
			if (!attackerSeen)
				return AttackerUnseen;

			if (missing <= 0)
				return Covered;

			if (coreUnderAttack)
				return CoreAttack;

			if (detachmentOut)
				return DetachmentOut;

			if (guardOnOtherAsset)
				return GuardBusy;

			return guardFar ? null : GuardNear;
		}

		/// <summary>DEFEND-IDLE-ARMY-01: the hit place has the first claim on a guard that is on its way elsewhere only when more own value stands there.</summary>
		public static bool WorthMore(long hitPlace, long guardPlace) => hitPlace > guardPlace;

		/// <summary>
		/// DEFEND-IDLE-ARMY-01: why the picked units stay after all; null = they go. They must cover the whole missing part. Out of a fight they go only when the units that stay there
		/// still cover what the guard sees by the same margin; without a known margin nobody goes.
		/// </summary>
		public static string PickBlocker(long going, long missing, bool fromFight, long rest, long seenAttack, int marginPercent)
		{
			if (going < missing)
				return TooWeak;

			if (!fromFight)
				return null;

			return marginPercent >= 0 && rest > 0 && rest >= DefendArbiterCA.Need(seenAttack, 0, marginPercent) ? null : RestTooWeak;
		}

		/// <summary>Straight-line travel time in ticks (distance and speed in WDist units, speed per tick). A unit that cannot move never arrives.</summary>
		public static int ArrivalTicks(int distance, int speed) => speed <= 0 ? int.MaxValue : distance / speed;

		/// <summary>Why the detachment is called back now; null = it stays.</summary>
		public static string EndReason(bool coreUnderAttack, int now, int lastContactTick, int quietTicks, int deadline)
		{
			if (coreUnderAttack)
				return CoreAttack;

			if (now >= deadline)
				return Deadline;

			return now - lastContactTick >= quietTicks ? Quiet : null;
		}
	}

	/// <summary>DEFEND-IDLE-ARMY-01: the last core attack per victim, as far as one question needs it: when was a building OTHER than this one last under a core attack? -1 = never.</summary>
	public sealed class CoreAttackVictims
	{
		uint last;
		int lastTick = -1;
		int otherTick = -1;

		public void Note(uint victim, int tick)
		{
			if (victim != last)
				otherTick = lastTick;

			last = victim;
			lastTick = tick;
		}

		public int OtherTick(uint victim) => victim == last ? otherTick : lastTick;
	}
}
