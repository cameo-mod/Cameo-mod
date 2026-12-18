#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>The keys of the team claim board, one builder per kind of claim (style of the existing string keys such as capture:type:id).</summary>
	public static class TeamClaimKeys
	{
		/// <summary>One member plans a crawl to a field; allies see the claim and pick another field (CRAWL D7).</summary>
		public static string CrawlPlan(int fieldId) => "crawlplan:" + fieldId.ToString(CultureInfo.InvariantCulture);
	}

	public enum ClaimOutcome
	{
		/// <summary>The key was free (or its claim had expired): the owner holds it now.</summary>
		Taken,

		/// <summary>The owner already held the key: its expiry is replaced.</summary>
		Renewed,

		/// <summary>Another owner holds a live claim.</summary>
		Refused,

		/// <summary>No key, a key longer than the bound, no owner, or an expiry that is not after now.</summary>
		Invalid,

		/// <summary>The table holds <see cref="ClaimTable{TOwner}.MaxClaims"/> live claims: nothing is evicted, the caller waits or picks another.</summary>
		Full,

		/// <summary>The caller's switch is off (board level only).</summary>
		NotArmed,
	}

	/// <summary>
	/// BOT-WORLD-MODEL-01 step 5 slice 7 (row bwm_team_claims, neutral): keyed team claims. World-free core of the TeamClaimBoard: <c>TryClaim(key, owner, now, untilTick)</c>, an owner-qualified
	/// <c>Release</c>, and <c>Holder</c>. Expiry by tick is the decay: a claim nobody renews frees itself, so a dead or stalled owner never holds a key for ever. Bounded: at most
	/// <see cref="MaxClaims"/> stored claims, keys at most <see cref="MaxKeyLength"/> long, a claim at most <see cref="MaxClaimTicks"/> long (a longer ask is clamped). A full table drops its expired
	/// claims first and refuses otherwise: a live claim is never evicted. Every decision reads one key; nothing depends on dictionary order. No random draw.
	/// </summary>
	public sealed class ClaimTable<TOwner>
		where TOwner : class
	{
		public const int MaxClaims = 64;
		public const int MaxKeyLength = 64;
		public const int MaxClaimTicks = 15000;

		readonly Dictionary<string, (TOwner Owner, int Until)> claims = new(StringComparer.Ordinal);
		readonly List<string> scratch = new(MaxClaims);

		/// <summary>Stored claims, live or expired and not yet dropped. Never above <see cref="MaxClaims"/>.</summary>
		public int Count => claims.Count;

		public ClaimOutcome TryClaim(string key, TOwner owner, int now, int untilTick)
		{
			if (string.IsNullOrEmpty(key) || key.Length > MaxKeyLength || owner == null || untilTick <= now)
				return ClaimOutcome.Invalid;

			var until = Math.Min(untilTick, now + MaxClaimTicks);
			if (claims.TryGetValue(key, out var held))
			{
				if (held.Until > now && !ReferenceEquals(held.Owner, owner))
					return ClaimOutcome.Refused;

				var renewed = held.Until > now;
				claims[key] = (owner, until);
				return renewed ? ClaimOutcome.Renewed : ClaimOutcome.Taken;
			}

			if (claims.Count >= MaxClaims)
			{
				DropExpired(now);
				if (claims.Count >= MaxClaims)
					return ClaimOutcome.Full;
			}

			claims[key] = (owner, until);
			return ClaimOutcome.Taken;
		}

		/// <summary>Owner-qualified: only the holder removes its claim. True = removed (live or expired).</summary>
		public bool Release(string key, TOwner owner)
		{
			if (string.IsNullOrEmpty(key) || owner == null || !claims.TryGetValue(key, out var held) || !ReferenceEquals(held.Owner, owner))
				return false;

			claims.Remove(key);
			return true;
		}

		/// <summary>
		/// Removes a claim whose owner the caller judges gone (a defeated player), so a dead owner never keeps a key until its expiry. Only a claim of ANOTHER owner than <paramref name="except"/>
		/// is removed. True = removed. Reads one key; no enumeration.
		/// </summary>
		public bool ReleaseWhere(string key, TOwner except, Predicate<TOwner> gone)
		{
			if (string.IsNullOrEmpty(key) || gone == null || !claims.TryGetValue(key, out var held) || ReferenceEquals(held.Owner, except) || !gone(held.Owner))
				return false;

			claims.Remove(key);
			return true;
		}

		/// <summary>The owner of a live claim on the key, else null.</summary>
		public TOwner Holder(string key, int now) =>
			!string.IsNullOrEmpty(key) && claims.TryGetValue(key, out var held) && held.Until > now ? held.Owner : null;

		public int LiveCount(int now)
		{
			var live = 0;
			foreach (var claim in claims.Values)
				if (claim.Until > now)
					live++;

			return live;
		}

		/// <summary>Drops every expired claim; returns how many. The result does not depend on enumeration order.</summary>
		public int DropExpired(int now)
		{
			scratch.Clear();
			foreach (var pair in claims)
				if (pair.Value.Until <= now)
					scratch.Add(pair.Key);

			for (var i = 0; i < scratch.Count; i++)
				claims.Remove(scratch[i]);

			return scratch.Count;
		}
	}
}
