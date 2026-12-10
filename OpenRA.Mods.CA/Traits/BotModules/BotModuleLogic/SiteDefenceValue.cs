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

using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// ORCH K2: the ONE published "site defended" value, owned by the DEF-Q9 defence allocator side (the site-defence stage lives next door in
	/// BaseBuilderQueueManagerCA.Pipeline01Defence.cs). Every module that asks how much friendly protection an actor gives a site reads it here
	/// (today: the EXP-FOLLOWUP-01 A2 friendly strength, own, allied and queued). T4 switches this to the Operational effect (DEF-Q9 ADDENDUM_03);
	/// ValuedCost until then. The switch happens inside this accessor only; callers do not change.
	/// </summary>
	public static class SiteDefenceValue
	{
		/// <summary>
		/// The friendly protection value of one actor type at a site. <paramref name="standing"/> = the placed actor (own or allied), null = a queued
		/// (committed, not yet operational) item. Today: the type's ValuedCost for both. T4: the Operational effect for a standing actor (alive, powered,
		/// armed) and none for a committed one, per DEF-Q9 ADDENDUM_03 "Operational versus committed".
		/// </summary>
		public static int Friendly(ActorInfo info, Actor standing = null) => info?.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;

		/// <summary>S19-R2 (Orchestrator S19 triage 39c3f57a): the three parts of a site's defence. Only Operational and TimelyCommitted protect the site.</summary>
		public enum Part { Operational, TimelyCommitted, Planned }

		/// <summary>
		/// S19-R2: a queued (committed) defence protects the site only if its predicted finish (the wait behind the items ahead of it in its queue plus its own
		/// remaining build time) is before the enemy arrives. <paramref name="enemyEtaTicks"/> &lt; 0 = no enemy ETA is known: the item is then judged against
		/// <paramref name="fallbackDeadlineTicks"/> (the refinery's completion). That is stricter than the pre-S19 rule, which counted an item whose own remaining
		/// time was at most the deadline (&lt;=, no wait ahead); here the wait ahead is included and finishing exactly at the deadline is too late.
		/// </summary>
		public static Part QueuedPart(long predictedFinishTicks, int enemyEtaTicks, int fallbackDeadlineTicks)
		{
			var deadline = enemyEtaTicks >= 0 ? enemyEtaTicks : fallbackDeadlineTicks;
			return predictedFinishTicks < deadline ? Part.TimelyCommitted : Part.Planned;
		}

		/// <summary>S19-R2: operational and timely committed defences count as protection; planned ones do not.</summary>
		public static bool Counts(Part part) => part != Part.Planned;
	}
}
