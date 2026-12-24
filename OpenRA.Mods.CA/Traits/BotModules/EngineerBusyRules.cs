#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string EngWaitBusy = "eng_wait_busy_01";
	}

	public static class EngineerBusyRules
	{
		public static bool Ready(int now, int deadline, in BotArmyBusyFact fact, CPos target, int age, int cells) =>
			now < deadline && fact.Contact && fact.Age >= 0 && fact.Age <= age &&
			(fact.Location - target).LengthSquared >= cells * cells;
	}
}
