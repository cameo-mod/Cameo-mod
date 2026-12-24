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
#if CAMEO_DEV_LOGGING
using System.Diagnostics;
#endif
using System.Linq;

namespace OpenRA.Mods.Common.Traits
{
	/// <summary>
	/// ENGINEER-TRANSPORT-COST-01 (row engineer_transport_cost_01): what one capture-run request of the transport commander may build once and read again.
	/// The scope lives for one synchronous call only. Inside that call the module creates and removes no actor, starts and cancels no production and spends
	/// no cash, so owner, type, queue membership, the buildable items and the live transport counts cannot change. Everything that can change inside the
	/// call (leases, reservations, cargo, requested production, queued items) is never kept here; the module reads it live as before.
	/// </summary>
	public sealed class FransCaptureRequestScope
	{
		/// <summary>Ends the scope at the end of the request, also on a refusal or an exception. The default value ends nothing.</summary>
		public readonly struct End : IDisposable
		{
			readonly FransCaptureRequestScope scope;

			public End(FransCaptureRequestScope scope)
			{
				this.scope = scope;
			}

			public void Dispose()
			{
				scope?.Close();
			}
		}

		readonly Dictionary<string, HashSet<string>> buildableByCategory = new(StringComparer.Ordinal);
		readonly Dictionary<string, int> liveByType = new(StringComparer.Ordinal);
		bool liveCounted;
#if CAMEO_DEV_LOGGING
		// ENGINEER-TRANSPORT-TIMING-01 (DEV only): what the open request built and asked, and since when it is open.
		long openedAt;
		string seat;
		int tick;
		int nameSets;
		int nameAsks;
		int liveWalks;
		int liveAsks;
#endif

		/// <summary>The owned transports by type, as FindAvailableTransports builds them. Null while closed or not built yet.</summary>
		public ILookup<string, Actor> OwnedByType { get; set; }

		/// <summary>The owner's production queues by category. Null while closed or not built yet.</summary>
		public ILookup<string, ProductionQueue> QueuesByCategory { get; set; }

		public bool IsOpen { get; private set; }

		/// <summary>Opens the scope when armed and not already open. A nested request keeps the outer scope and ends nothing.</summary>
		public End Begin(bool armed)
		{
			if (!armed || IsOpen)
				return default;

			IsOpen = true;
#if CAMEO_DEV_LOGGING
			openedAt = Stopwatch.GetTimestamp();
#endif
			return new End(this);
		}

#if CAMEO_DEV_LOGGING
		/// <summary>ENGINEER-TRANSPORT-TIMING-01 (DEV only): names the open request for its one log line. Without a label nothing is written.</summary>
		public void Label(string seat, int tick)
		{
			if (!IsOpen || this.seat != null)
				return;

			this.seat = seat;
			this.tick = tick;
		}
#endif

		void Close()
		{
#if CAMEO_DEV_LOGGING
			if (seat != null)
			{
				var us = (Stopwatch.GetTimestamp() - openedAt) * 1000000L / Stopwatch.Frequency;
				if (us >= 2000)
					Log.Write("debug", $"ENG-TRANSPORT-SCOPE-01 seat={seat} tick={tick} open_us={us} index={(OwnedByType != null ? 1 : 0)} queue_list={(QueuesByCategory != null ? 1 : 0)} name_sets={nameSets} name_asks={nameAsks} live_walks={liveWalks} live_asks={liveAsks}");
			}

			seat = null;
			nameSets = nameAsks = liveWalks = liveAsks = 0;
#endif
			OwnedByType = null;
			QueuesByCategory = null;
			buildableByCategory.Clear();
			liveByType.Clear();
			liveCounted = false;
			IsOpen = false;
		}

		/// <summary>
		/// Same answer as: any category has a live queue whose items contain the type. The item names of a category are collected once per scope.
		/// </summary>
		public bool AnyCategoryBuilds<TQueue>(IEnumerable<string> categories, string type, Func<string, IEnumerable<TQueue>> queuesOf,
			Func<TQueue, bool> live, Func<TQueue, IEnumerable<string>> itemNames)
		{
			foreach (var category in categories)
			{
#if CAMEO_DEV_LOGGING
				nameAsks++;
#endif
				if (!buildableByCategory.TryGetValue(category, out var names))
				{
					names = new HashSet<string>(StringComparer.Ordinal);
#if CAMEO_DEV_LOGGING
					nameSets++;
#endif
					foreach (var queue in queuesOf(category))
						if (live(queue))
							foreach (var name in itemNames(queue))
								names.Add(name);

					buildableByCategory[category] = names;
				}

				if (names.Contains(type))
					return true;
			}

			return false;
		}

		/// <summary>Same answer as: actors.Count(a => live(a) &amp;&amp; nameOf(a) == type). The actors are walked once per scope.</summary>
		public int LiveCount<TActor>(IEnumerable<TActor> actors, Func<TActor, bool> live, Func<TActor, string> nameOf, string type)
		{
#if CAMEO_DEV_LOGGING
			liveAsks++;
#endif
			if (!liveCounted)
			{
#if CAMEO_DEV_LOGGING
				liveWalks++;
#endif
				foreach (var actor in actors)
				{
					if (!live(actor))
						continue;

					var name = nameOf(actor);
					liveByType[name] = liveByType.TryGetValue(name, out var count) ? count + 1 : 1;
				}

				liveCounted = true;
			}

			return liveByType.TryGetValue(type, out var total) ? total : 0;
		}
	}
}
