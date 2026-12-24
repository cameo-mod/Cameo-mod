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
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class EngineerBotModuleInfo
	{
		[Desc("ENGINEER-DROP-SCAN-COST-01 (row engineer_drop_scan_cost_01): a Trigger A drop scan that found no target to try is not repeated until",
			"DropScanSkipTicks have passed, or the number of free capturers or the transport supply changes. A new or lost target is seen when the window",
			"ends. Never skipped while a drop run is under way. Also: the target list tests the type list first, and Trigger A and the",
			"regular drop of one visit share one scan. False = every scan runs in full, as before.")]
		public readonly bool DropScanCost = false;

		[Desc("ENGINEER-DROP-SCAN-COST-01: the longest time, in ticks, a Trigger A scan without a try is not repeated (250 = 10 seconds).",
			"Seats use slightly shorter windows so they do not rescan together. 0 = never skip.")]
		public readonly int DropScanSkipTicks = 250;
	}

	/// <summary>
	/// ENGINEER-DROP-SCAN-COST-01: the cheap sign a Trigger A drop scan is taken with, and what a scan without a try leaves behind.
	/// Free of world state so it can be tested. A scan is skipped only while the window is open and the sign of now equals the remembered one.
	/// </summary>
	public struct EngineerDropScanMemo
	{
		public bool Set;
		public int Until;
		public int Capturers;
		public int Transport;

		/// <summary>The window of a seat: never longer than the configured ticks; seats 1 to 4 (modulo 5) are 4 % shorter each.</summary>
		public static int WindowTicks(int ticks, int seat) =>
			ticks <= 0 ? 0 : Math.Max(1, ticks - Math.Abs(seat % 5) * (ticks / 25));

		/// <summary>The sign of a scan at this tick. A window of 0 or less gives no sign, so nothing is ever skipped.</summary>
		public static EngineerDropScanMemo Sign(int tick, int window, int capturers, int transport) =>
			window <= 0 ? default : new EngineerDropScanMemo
			{
				Set = true, Until = tick + window, Capturers = capturers, Transport = transport
			};

		/// <summary>Why the scan must run now; null = it may be skipped.</summary>
		public readonly string Reopened(int tick, EngineerDropScanMemo now, bool runActive)
		{
			if (!Set || !now.Set)
				return "none";
			if (runActive)
				return "run";
			if (tick >= Until)
				return "window";
			if (now.Capturers != Capturers)
				return "capturers";
			if (now.Transport != Transport)
				return "transport";
			return null;
		}

		public readonly bool Holds(int tick, EngineerDropScanMemo now, bool runActive) => Reopened(tick, now, runActive) == null;
	}

	public partial class EngineerBotModule
	{
		readonly Dictionary<ActorInfo, bool> dropTypeListedByInfo = new();
		EngineerDropScanMemo dropScanMemo;
		int dropScanCacheTick = -1;
		List<Actor> dropScanCapturers;
		List<Actor> dropScanTargets;

		bool DropScanCostOn => Info.DropScanCost;

		// The cheapest test of the target list, moved to the front and remembered per actor type. The list still applies it at its old place.
		bool DropTypeListed(Actor target)
		{
			if (capturableTypes.Count == 0)
				return true;

			if (!dropTypeListedByInfo.TryGetValue(target.Info, out var listed))
				dropTypeListedByInfo[target.Info] = listed = capturableTypes.Contains(target.Info.Name.ToLowerInvariant());

			return listed;
		}

		// The sign of a Trigger A scan: only values that cost nothing extra. A new or lost target is seen when the window ends.
		EngineerDropScanMemo DropScanSign(int capturers, int transport) =>
			EngineerDropScanMemo.Sign(world.WorldTick, EngineerDropScanMemo.WindowTicks(Info.DropScanSkipTicks, DropSeat()), capturers, transport);

		bool DropRunActive()
		{
			foreach (var job in assigned.Values)
				if (job.ViaTransport)
					return true;

			return false;
		}

		int DropSeat() => Math.Max(0, Array.IndexOf(world.Players, player));

#if CAMEO_DEV_LOGGING
		// ENGINEER-DROP-SCAN-TIMING-01 (DEV only): counts the held visits and names what ended the skip.
		int dropScanHeldVisits;

		bool DropScanHeldDev(string reopened)
		{
			if (reopened == null)
			{
				dropScanHeldVisits++;
				return true;
			}

			if (dropScanHeldVisits > 0 && world.WorldTick > 10 && OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"ENG-DROP-SCAN-SKIP-01 seat={player.InternalName} tick={world.WorldTick} held_visits={dropScanHeldVisits} reopened={reopened}");

			dropScanHeldVisits = 0;
			return false;
		}
#endif
	}
}
