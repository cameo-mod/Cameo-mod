#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// READY-PLACE-TIME-01: a READY building is looked at when it turns ready, not when the queue sweep next comes round, and a hold ends early enough for
	// the order to arrive inside the ready limit. Both only choose which manager this visit runs and when its sweep is due: one manager per visit as before.
	public partial class BaseBuilderBotModuleCA
	{
		sealed class ReadyWake
		{
			public bool Ready;
			public bool Deadline;
		}

		readonly ConditionalWeakTable<ProductionItem, ReadyWake> readyWakes = new();
		AblationLatch ablateReadyWake;
		AblationLatch ablateReadyDeadline;

		bool ReadyPlaceWakeOn => switchesActive && Info.ReadyPlaceWake && !ablateReadyWake.Off(player, AblationIds.ReadyPlaceWake01);

		bool ReadyPlaceDeadlineOn => ReadyWatchdogArmed && Info.ReadyPlaceDeadline
			&& !ablateReadyDeadline.Off(player, AblationIds.ReadyPlaceDeadline01);

		/// <summary>Ticks a hold on a READY building ends before the ready limit. 0 with the row off.</summary>
		internal int ReadyOrderMargin => ReadyPlaceDeadlineOn ? ReadyPlaceTimeCA.OrderMargin(Info.ReadyWatchdogTicks, PaceGap) : 0;

		internal bool ReadyOrderDeadline(ProductionItem item) =>
			ReadyOrderMargin > 0 && world.WorldTick - CrawlReadyAt(item) >= Info.ReadyWatchdogTicks - ReadyOrderMargin;

		// Asked for each READY head; true at most twice per item: when it is first seen ready, and when its holds end.
		bool ReadyWakeWanted(ProductionItem item)
		{
			var wake = readyWakes.GetValue(item, static _ => new ReadyWake());
			if (!wake.Ready && ReadyPlaceWakeOn)
			{
				wake.Ready = true;
				return true;
			}

			if (!wake.Deadline && ReadyOrderDeadline(item))
			{
				wake.Deadline = true;
				return true;
			}

			return false;
		}
	}

	public static partial class AblationIds
	{
		public const string ReadyPlaceWake01 = "ready_place_wake_01";
		public const string ReadyPlaceDeadline01 = "ready_place_deadline_01";
	}
}
