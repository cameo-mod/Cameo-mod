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

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// BQ-ORDER-01 (USER 12-18, PT1217_USER_VS_BOT_01 rows 1-2; row bq_order_01): the Building queue's ADMISSION ORDER. While a production building is wanted (the opening's first barracks is
	/// missing, or the economy state is Surplus and none is in flight) the crawl link waits behind it, so 13 crawl power plants no longer sit in front of the first barracks. Pure rule, no
	/// world access. What the link IS and where it goes stays the crawl planner's (CRAWL-FRONT-01); power still obeys its own target (1.25x / +500); front defence and the MCV prerequisite keep their place.
	/// </summary>
	public static class BqOrderCA
	{
		public const string WindowKnob = "bb.bq_order_window_ticks";
		public const int MinWindow = 300;
		public const int MaxWindow = 3000;

		/// <summary>Longest gap between two reads that counts as elapsed time: a sparse sweep cannot spend the window in one step.</summary>
		public const int MaxStepTicks = 250;

		/// <summary>The planner wants of S2b with the crawl link left out. The link stays when it is also the MCV prerequisite or the front defence (that want is not a link want).</summary>
		public static IReadOnlyList<string> WithoutLink(IReadOnlyList<string> wants, string link, string mcvPrerequisite, string frontDefence)
		{
			if (link == null || link == mcvPrerequisite || link == frontDefence)
				return wants;

			var kept = new List<string>(wants.Count);
			foreach (var want in wants)
				if (want != link)
					kept.Add(want);

			return kept;
		}

		/// <summary>
		/// A production building is wanted now: the opening has no barracks owned or queued (and one is buildable), or the economy state is Surplus with no production building in flight.
		/// </summary>
		public static bool ProductionWanted(bool openingActive, int barracksOwnedOrQueued, bool barracksBuildable, bool surplus, int pendingProducers) =>
			(openingActive && barracksOwnedOrQueued == 0 && barracksBuildable) || (surplus && pendingProducers == 0);
	}

	/// <summary>
	/// The hold of BQ-ORDER-01: while a production building is wanted the crawl link is held; the held time adds up (a read never counts more than MaxStepTicks) and at the learned
	/// window the hold is SPENT, the link goes on (a safety gate needs a decay: a production want that cannot start, e.g. no space or every type at its limit, never stops the crawl for good).
	/// A read with no production want resets everything: a production building in flight or standing ends the hold, the next want starts a new window.
	/// </summary>
	public sealed class BqOrderMachine
	{
		int heldTicks;
		int lastTick = -1;
		bool spent;

		public bool Holding { get; private set; }
		public bool Spent => spent;
		public int HeldTicks => heldTicks;

		/// <summary>Reads the want at <paramref name="now"/>; returns whether the crawl link is held for this sweep.</summary>
		public bool Step(int now, bool wanted, int windowTicks)
		{
			var dt = lastTick < 0 ? 0 : Math.Clamp(now - lastTick, 0, BqOrderCA.MaxStepTicks);
			lastTick = now;
			if (!wanted)
			{
				heldTicks = 0;
				spent = false;
				return Holding = false;
			}

			if (!spent)
			{
				heldTicks += dt;
				if (heldTicks >= Math.Clamp(windowTicks, BqOrderCA.MinWindow, BqOrderCA.MaxWindow))
					spent = true;
			}

			return Holding = !spent;
		}
	}
}
