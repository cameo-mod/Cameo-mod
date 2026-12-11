#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// WIRE-FIX-01 A1 (audit 4b7e17bf; design WIRE_FIX_01_A1_SELF_ABILITY_DESIGN_02 865cb2f8, Sonnet e229aa26 C4): a unit's own ability order passes the order gate
	/// although another module holds the unit, at most once per gap. The rule is world-free so tests drive it with plain values; ModularBot supplies them.
	/// The pass never claims, renews or ends a lease: the holder keeps the unit.
	/// </summary>
	public static class BotSelfAbility
	{
		/// <summary>The one issuer whose orders are a unit's own trigger (IssueOrderToBot and its relatives), as for the Unload exception.</summary>
		public const string Issuer = "ExternalBotOrdersManager";

		/// <summary>The toggle order: it deploys an undeployed unit and UNDEPLOYS a deployed one, so it passes only in the deploy direction (C4).</summary>
		public const string DeployOrder = "GrantConditionOnDeploy";

		/// <summary>DEPLOY-ABILITY-01 (Orchestrator ruling): DeployBotModule may also issue the unit's timed order, and only that one (self-target, no Move, no lease).</summary>
		public const string TimedIssuer = "DeployBotModule";

		/// <summary>The timed ability order (GrantTimedConditionOnDeploy). It is one-way, so the C4 undeploy rule does not apply to it.</summary>
		public const string TimedOrder = "GrantTimedConditionOnDeploy";

		public const int MinGapTicks = 25;
		public const int MaxGapTicks = 1500;

		public static int ClampGap(int gapTicks) => Math.Clamp(gapTicks, MinGapTicks, MaxGapTicks);

		/// <summary>
		/// Rules 1-4 and C4: the issuer is the external trigger manager, the order is the unit's own (not grouped, not the player actor), carries no target and is on the armed list;
		/// the deploy toggle additionally needs the unit to be undeployed. An empty or missing list = the row is off = never a candidate.
		/// </summary>
		public static bool Candidate(string issuer, string order, bool hasTarget, bool grouped, bool isPlayerActor, ICollection<string> armed, bool undeployed)
		{
			if (armed == null || armed.Count == 0 || order == null || issuer == null)
				return false;

			var type = BotIssuer.TypeOf(issuer);
			var fromOwnTrigger = type == Issuer || (type == TimedIssuer && order == TimedOrder);
			if (hasTarget || grouped || isPlayerActor || !fromOwnTrigger || !armed.Contains(order))
				return false;

			return order != DeployOrder || undeployed;
		}

		/// <summary>Rule 5: no pass on this unit in the last `gapTicks` ticks (clamped to the bounds). No earlier pass = open.</summary>
		public static bool GapOpen(int? lastPassTick, int now, int gapTicks) => lastPassTick == null || now - lastPassTick.Value >= ClampGap(gapTicks);

		/// <summary>The whole rule: a candidate whose gap is open.</summary>
		public static bool SelfAbilityPass(string issuer, string order, bool hasTarget, bool grouped, bool isPlayerActor, ICollection<string> armed, bool undeployed,
			int? lastPassTick, int now, int gapTicks) =>
			Candidate(issuer, order, hasTarget, grouped, isPlayerActor, armed, undeployed) && GapOpen(lastPassTick, now, gapTicks);
	}

	/// <summary>The tick of each unit's last self-ability pass. Written only when a passed order was dispatched; a capped order does not move the window.</summary>
	public sealed class BotSelfAbilityStamps<TKey>
	{
		readonly Dictionary<TKey, int> last = [];
		readonly List<TKey> scratch = [];

		public int Count => last.Count;

		public int? LastPass(TKey unit) => last.TryGetValue(unit, out var tick) ? tick : null;

		public void NotePass(TKey unit, int now) => last[unit] = now;

		/// <summary>Drops the stamps of units that are gone, and those older than the largest gap (they can no longer cap anything). Returns the number dropped.</summary>
		public int Prune(int now, Func<TKey, bool> gone)
		{
			scratch.Clear();
			foreach (var kv in last)
				if (now - kv.Value >= BotSelfAbility.MaxGapTicks || (gone != null && gone(kv.Key)))
					scratch.Add(kv.Key);

			foreach (var key in scratch)
				last.Remove(key);

			return scratch.Count;
		}
	}
}
