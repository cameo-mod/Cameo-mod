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

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// CRAWL-FRONT-01 F3 (row crawl_front_pace, restraint; design CRAWL_FRONT_01_DESIGN_FABLE_02 section 2): the crawl's PACE, never its place or type. The held index A is the farthest sampled route node,
	/// counted from the base with no gap, where the own cover (army value near the node plus defence value near it) reaches the learned minimum AND the learned percent of the remembered enemy threat there.
	/// A new link at the head is admitted only while head - A is at most lead(t) = crawl.lead_cells + t / crawl.lead_decay_ticks; t = ticks since the first refusal of the current wait. The growing lead is the exit:
	/// with no army the crawl still goes on, at about one cell per lead_decay_ticks. The clock belongs to the WAIT, not to A: A comes from live unit positions and flickers, so a moved A never restarts it
	/// (an arriving army shrinks the gap and the grown lead admits at once); only a gap within the base lead ends the wait. Integer maths, no random draw, no world.
	/// </summary>
	public static class CrawlFront
	{
		public const string LeadCellsKnob = "crawl.lead_cells";
		public const string LeadDecayKnob = "crawl.lead_decay_ticks";
		public const string HeldCoverKnob = "crawl.held_cover_value";
		public const string HeldGuardKnob = "crawl.held_guard_pct";

		public const int MinLeadCells = 2;
		public const int MaxLeadCells = 40;
		public const int MinLeadDecay = 30;
		public const int MaxLeadDecay = 600;
		public const int MinHeldCover = 100;
		public const int MaxHeldCover = 6000;
		public const int MinHeldGuardPct = 50;
		public const int MaxHeldGuardPct = 300;

		/// <summary>The most route nodes one reading samples (the corridor sample bound, 16): every array of the reading is this long.</summary>
		public const int MaxSamples = 16;

		const int MaxLead = 10000;

		public static int ClampLeadCells(int v) => Math.Clamp(v, MinLeadCells, MaxLeadCells);
		public static int ClampLeadDecay(int v) => Math.Clamp(v, MinLeadDecay, MaxLeadDecay);
		public static int ClampHeldCover(int v) => Math.Clamp(v, MinHeldCover, MaxHeldCover);
		public static int ClampHeldGuardPct(int v) => Math.Clamp(v, MinHeldGuardPct, MaxHeldGuardPct);

		/// <summary>A node is held when the own cover reaches the minimum (an empty node never is) and the percent of the remembered threat there (no threat = the minimum alone).</summary>
		public static bool NodeHeld(int cover, int threat, int minCover, int guardPct) =>
			cover >= Math.Max(1, minCover) && cover * 100L >= Math.Max(0, threat) * (long)Math.Max(0, guardPct);

		/// <summary>
		/// The held index: the route index of the last held sample of the unbroken run that starts at the first sample (nearest the base). -1 = the first sample is not held. A gap ends the run:
		/// a held node beyond an unheld one does not count. <paramref name="count"/> samples are read, at most <see cref="MaxSamples"/>.
		/// </summary>
		public static int HeldIndex(int[] routeIndex, int[] cover, int[] threat, int count, int minCover, int guardPct)
		{
			var held = -1;
			var n = Math.Min(count, MaxSamples);
			for (var i = 0; i < n; i++)
			{
				if (!NodeHeld(cover[i], threat[i], minCover, guardPct))
					break;

				held = routeIndex[i];
			}

			return held;
		}

		/// <summary>The lead after <paramref name="refusedTicks"/> of refusal: the learned cells plus one cell per decay interval (the exit), clamped.</summary>
		public static int Lead(int leadCells, int decayTicks, int refusedTicks) =>
			(int)Math.Min(MaxLead, ClampLeadCells(leadCells) + Math.Max(0, refusedTicks) / (long)ClampLeadDecay(decayTicks));

		/// <summary>
		/// One plan of the pace gate. <paramref name="clockSince"/> is the gate's state: the tick of the first refusal of the current wait (-1 = not waiting). It starts at the first refusal and is cleared
		/// only when the gap is within the base lead (no wait needed), never by a change of the held index. True = the next link may be wanted.
		/// </summary>
		public static bool Admit(int head, int held, ref int clockSince, int now, int leadCells, int decayTicks, out int lead, out int gap)
		{
			gap = head - held;
			var baseLead = ClampLeadCells(leadCells);
			if (gap <= baseLead)
			{
				clockSince = -1;
				lead = baseLead;
				return true;
			}

			if (clockSince < 0 || now < clockSince)
				clockSince = now;

			lead = Lead(leadCells, decayTicks, now - clockSince);
			return gap <= lead;
		}
	}
}
