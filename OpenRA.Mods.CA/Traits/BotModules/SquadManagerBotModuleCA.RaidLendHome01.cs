#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string RaidLendHome = "raid_lend_home_01";
	}

	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("IDLE-ARMY-AFTER-RELEASE-01: a raid that is still forming gives its units back to the pool while the home defence is short of value, and takes",
			"units again when no home threat is left. No raid starts forming meanwhile. Needs SneakRaidsMore.")]
		public readonly bool RaidLendHome = false;
	}

	/// <summary>IDLE-ARMY-AFTER-RELEASE-01: when a forming raid lends its units to the home defence.</summary>
	public static class RaidLendHomeCA
	{
		/// <summary>
		/// Lending starts when the shared split gives protection a value, and ends only when no home threat is left. The lent units raise the home defence, so the
		/// need alone would fall to 0, the raid would take them back and the need would rise again.
		/// </summary>
		public static bool Lent(bool lent, long need, bool threat) => need > 0 || (lent && threat);
	}

	// 12-bot game of 2026-12-25 (d83f02a3): 187 raids formed, 2 left. In 200 of 1,715 looks at a forming raid the home defence was short of value while the raid's units stood in a
	// squad that takes no orders.
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateRaidLendHome;
		bool RaidLendHomeOn => Info.RaidLendHome && !ablateRaidLendHome.Off(Player, AblationIds.RaidLendHome);

		/// <summary>The home defence is short of value now (the split of this scan): no new raid starts forming.</summary>
		bool RaidWaitsForHome => RaidLendHomeOn && pressureSplit.Protection > 0;

		sealed partial class TankSneakPlay
		{
			bool lent;

			/// <summary>
			/// True while the units of a forming raid are lent. The raid stays in Forming, its clock runs on, and it claims and orders nothing.
			/// The units go back the way every raid ends: released to the pool with one grouped Stop, so the home answers can take them.
			/// </summary>
			bool LendToHome(int now, IPressureContext ctx)
			{
				var next = m.RaidLendHomeOn && RaidLendHomeCA.Lent(lent, m.pressureSplit.Protection, m.StalemateUrgency?.StalemateHomeThreat == true);
				if (next != lent)
				{
					lent = next;
					Report(lent ? "lend" : "resume", "none");
				}

				if (!lent)
					return false;

				if (ids.Count > 0)
				{
					ctx.Release(Id, ids);
					ids.Clear();
				}

				// The group must be complete again before it leaves, and a route search belongs to the leader that asked for it.
				readyTick = -1;
				deferredSite = null;
				if (now - startTick > m.Info.TankSneakFormTimeoutTicks)
					End(now, ctx, "lent_home");

				return true;
			}
		}
	}
}
