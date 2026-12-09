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
