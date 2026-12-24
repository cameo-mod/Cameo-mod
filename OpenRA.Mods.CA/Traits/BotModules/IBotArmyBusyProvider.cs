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
		public const string ArmyBusyFact = "army_busy_fact_01";
	}

	/// <summary>One observed concentration, relative to this seat's remembered army of that enemy. Age at read time.</summary>
	public readonly record struct BotArmyBusyFact(CPos Location, int Value, int SharePermille, int SinceTick, int SeenTick, int Age, bool Contact);

	public interface IBotArmyBusyProvider
	{
		bool TryArmyBusy(OpenRA.Player enemy, out BotArmyBusyFact fact);
	}
}
