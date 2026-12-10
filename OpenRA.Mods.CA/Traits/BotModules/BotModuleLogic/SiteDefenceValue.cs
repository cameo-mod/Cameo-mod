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
	}
}
