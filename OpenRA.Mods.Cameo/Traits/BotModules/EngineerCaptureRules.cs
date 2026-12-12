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

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>C7 slice (b): the memo of one refused capture site. It lives for the game: ActorIDs are never reused, so a new
	/// actor never has a memo. A success does not drop it; it resets Attempts (see RouteRetryRules.Accept).</summary>
	public sealed class RouteRetryMemo
	{
		public int Attempts;
		public int NextTick;
	}

	/// <summary>C7 slice (b), pure and testable without a world. Each refusal doubles the wait up to the cap; a site is never
	/// dropped at the cap. Once due, a site gets one route retry per pass (C5). Waits are overflow-safe.</summary>
	public static class RouteRetryRules
	{
		/// <summary>The learned knob that replaces the base wait (via RefineryLearn.Resolve); bounds are MinBaseTicks and the cap.</summary>
		public const string LearnedKnob = "engineer.route_retry_backoff";
		public const int MinBaseTicks = 20;
		/// <summary>The learned knob that replaces the cap (RCA_03; learnables ruling 12-12). Bounds: MinBaseTicks..MaxCapTicks.</summary>
		public const string LearnedCapKnob = "engineer.route_retry_cap";
		public const int MaxCapTicks = 6400;
		/// <summary>The learned exposure limit of a safe route (RCA_03; learnables ruling 12-12). The mode (-1, 0 or more) stays on the config; this value is the limit once a route is scored.</summary>
		public const string LearnedExposedKnob = "engineer.route_exposed_cells";
		public const int MaxExposedCellsBound = 64;
		public const int MaxAttempts = 20;

		/// <summary>The wait after the given number of refusals: base doubled per refusal after the first, at most maxTicks.</summary>
		public static int WaitTicks(int baseTicks, int maxTicks, int attempts)
		{
			var cap = Math.Max(0, maxTicks);
			var shift = Math.Clamp(attempts - 1, 0, 30);
			var wait = (long)Math.Max(0, baseTicks) << shift;
			return (int)Math.Min(cap, wait);
		}

		/// <summary>The tick a wait ends on, saturated at int.MaxValue.</summary>
		public static int NextTick(int worldTick, int waitTicks) =>
			(int)Math.Min(int.MaxValue, (long)worldTick + Math.Max(0, waitTicks));

		/// <summary>A refusal: one more attempt, and the next route check waits for the new wait.</summary>
		public static void Refuse(Dictionary<uint, RouteRetryMemo> memos, uint actorId, int worldTick, int baseTicks, int maxTicks)
		{
			var memo = memos.TryGetValue(actorId, out var existing) ? existing : new RouteRetryMemo();
			memo.Attempts = Math.Min(memo.Attempts + 1, MaxAttempts);
			memo.NextTick = NextTick(worldTick, WaitTicks(baseTicks, maxTicks, memo.Attempts));
			memos[actorId] = memo;
		}

		/// <summary>A route was accepted for the site: the next refusal starts from the base wait again (S1).</summary>
		public static void Accept(Dictionary<uint, RouteRetryMemo> memos, uint actorId)
		{
			if (memos.TryGetValue(actorId, out var memo))
				memo.Attempts = 0;
		}

		/// <summary>True = do not route-check this site now. With the switch off nothing is held. A site with no memo is never held.
		/// A held site is one whose wait has not ended, or a due site after this pass has used its one retry.</summary>
		public static bool Held(Dictionary<uint, RouteRetryMemo> memos, uint actorId, bool switchOn, int worldTick, ref int retriesThisPass)
		{
			if (!switchOn || !memos.TryGetValue(actorId, out var memo))
				return false;

			if (worldTick < memo.NextTick || retriesThisPass >= 1)
				return true;

			retriesThisPass++;
			return false;
		}
	}

	/// <summary>ENG-HANDOFF (design 05 section 4.6): what the last transport hand-off for one (target, engineer landmass) pair ended as.</summary>
	public enum ReachVerdict : byte { HandoffQueued, HandoffRefused }

	/// <summary>The memo key. LandmassId 0 = the engineer's landmass is not known (no topology): such a key never carries an Unreachable cause.</summary>
	public readonly record struct ReachKey(uint TargetId, int LandmassId);

	/// <summary>One hand-off answer and the three stamps it was given under. A hit needs all three unchanged and a tick before RetryTick.</summary>
	public sealed class ReachMemo
	{
		public ReachVerdict Verdict;
		public bool Unreachable;
		public int Generation;
		public int OwnerKey;
		public int Availability;
		public int Attempts;
		public int RetryTick;
	}

	/// <summary>ENG-HANDOFF, pure and testable without a world. The memo only ever suppresses a transport hand-off (and its row); it never
	/// suppresses the foot route test, because exposure changes tick by tick. A refusal waits the route-retry doubling wait, so a provider whose
	/// stamp never moves is asked again after the wait, twice the wait, and so on up to the cap: the memo cannot freeze a site for a game.</summary>
	public static class ReachMemoRules
	{
		/// <summary>The landmass verdict: true only when the topology is ready, the engineer's landmass is known, the target has at least one
		/// known landmass around its footprint, and none of them is the engineer's. It is a label for the row and the memo; the caller still
		/// runs the foot route test (the topology probe is a vehicle, and infantry may pass where it cannot).</summary>
		public static bool OnOtherLandmass(bool topologyReady, int engineerLandmassId, IEnumerable<int> targetLandmassIds)
		{
			if (!topologyReady || engineerLandmassId == 0 || targetLandmassIds == null)
				return false;

			var any = false;
			foreach (var id in targetLandmassIds)
			{
				if (id == 0)
					continue;

				if (id == engineerLandmassId)
					return false;

				any = true;
			}

			return any;
		}

		/// <summary>True when an entry exists and any of its three stamps differs from the current ones.</summary>
		public static bool StampsMoved(Dictionary<ReachKey, ReachMemo> memos, ReachKey key, int generation, int ownerKey, int availability) =>
			memos.TryGetValue(key, out var memo) && (memo.Generation != generation || memo.OwnerKey != ownerKey || memo.Availability != availability);

		/// <summary>True = skip the hand-off silently: the same answer is still current and its wait has not ended.</summary>
		public static bool Hit(Dictionary<ReachKey, ReachMemo> memos, ReachKey key, int generation, int ownerKey, int availability, int worldTick) =>
			memos.TryGetValue(key, out var memo) && memo.Generation == generation && memo.OwnerKey == ownerKey
				&& memo.Availability == availability && worldTick < memo.RetryTick;

		/// <summary>Store the answer of one hand-off. Returns true when the verdict or its cause differs from the stored one (the caller writes
		/// one row per change, not one per pass). A refusal lengthens the wait; an accepted run starts the next refusal from the base wait.
		/// An Unreachable cause is never stored without a landmass id.</summary>
		public static bool Store(Dictionary<ReachKey, ReachMemo> memos, ReachKey key, ReachVerdict verdict, bool unreachable,
			int generation, int ownerKey, int availability, int worldTick, int baseTicks, int maxTicks)
		{
			unreachable &= key.LandmassId != 0;
			var known = memos.TryGetValue(key, out var memo);
			var changed = !known || memo.Verdict != verdict || memo.Unreachable != unreachable;
			memo ??= new ReachMemo();
			memo.Verdict = verdict;
			memo.Unreachable = unreachable;
			memo.Generation = generation;
			memo.OwnerKey = ownerKey;
			memo.Availability = availability;
			memo.Attempts = verdict == ReachVerdict.HandoffQueued ? 0 : Math.Min(memo.Attempts + 1, RouteRetryRules.MaxAttempts);
			memo.RetryTick = RouteRetryRules.NextTick(worldTick, RouteRetryRules.WaitTicks(baseTicks, maxTicks, memo.Attempts));
			memos[key] = memo;
			return changed;
		}

		/// <summary>Drop the entries of targets that are no longer live capture targets. The map stays bounded by live targets x landmasses.</summary>
		public static int DropDead(Dictionary<ReachKey, ReachMemo> memos, Func<uint, bool> isLive)
		{
			List<ReachKey> dead = null;
			foreach (var key in memos.Keys)
				if (!isLive(key.TargetId))
					(dead ??= []).Add(key);

			if (dead == null)
				return 0;

			foreach (var key in dead)
				memos.Remove(key);

			return dead.Count;
		}

		/// <summary>The per-bot cap: at most one provider call per world tick across every refusal site. True = this call may go; the tick is taken.</summary>
		public static bool TakeCallSlot(ref int lastCallTick, int worldTick)
		{
			if (lastCallTick == worldTick)
				return false;

			lastCallTick = worldTick;
			return true;
		}
	}

	/// <summary>C7 slice (c): the receipt rows of one ended capture attempt. Observation only, decision log only.</summary>
	public static class CaptureReceipts
	{
		/// <summary>The rows one ended attempt writes. An untagged attempt (no pass) writes none. A Success the bot sees its own
		/// ownership of is "ownership_changed"; every other tagged end is "ended". An order alone is never an end, so it writes none.</summary>
		public static IReadOnlyList<string> EndRows(string pass, bool success, bool seesOwnership)
		{
			if (pass == null)
				return [];

			if (success && seesOwnership)
				return ["ownership_changed"];

			return ["ended"];
		}
	}
}
