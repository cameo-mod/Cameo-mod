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
using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Text;
using System.Threading;

namespace OpenRA.Mods.Cameo.Traits
{
	// GC-PAUSE-PHASES-01 (DEV only): how a long GC stop splits into stopping the threads, the collector's work and the restart, and how many GC
	// handles and sync blocks are alive. The gc2 row of FrameProbeDev gives only the length of the stop at the end of a background gen2 (230 to 290 ms).
	// The runtime publishes the rest as events of
	// the provider Microsoft-Windows-DotNETRuntime with the GC keyword (0x1) at the Informational level:
	//   9, 8   GCSuspendEEBegin_V1, GCSuspendEEEnd_V1: the time to stop the managed threads.
	//   7, 3   GCRestartEEBegin_V1, GCRestartEEEnd_V1: the end of the stop.
	//   1, 2   GCStart_V2, GCEnd_V1: index, generation, reason and type (1 = background) of a collection that starts or ends inside the stop.
	//   4      GCHeapStats_V2: generation sizes, GC handle count, sync block count, pinned objects.
	// This listener takes those events on the runtime's dispatch thread and keeps: every event of a stop of LongStopUs or more, and one heap
	// statistics event per StatsEveryUs. FrameProbeDev writes them as gc_ev rows on the game thread.
	// NOT here: the collector's five phase times (event 205). They are an array field, and an in-process listener does not get array fields (Workhorse,
	// review 7e2f2f23). They need the runtime's own trace file: DOTNET_EnableEventPipe for the one measured game.
	// Observation only: nothing here is read by the simulation. With the listener on, the collector sends a few events per collection; that is the
	// whole cost. The official build has no Dev assembly, so no listener.
	sealed class GcPhaseTapDev : EventListener
	{
		internal struct Row
		{
			public int Id;
			public string Name;
			public long UtcUs;
			public long Thread;
			public long StopUs;
			public string Data;
		}

		internal const string Provider = "Microsoft-Windows-DotNETRuntime";
		internal const long LongStopUs = 20000;
		internal const long StatsEveryUs = 10000000;
		internal const int MaxQueued = 4096;
		internal const int MaxData = 600;

		const int StopCapacity = 16;
		const long UnixEpochTicks = 621355968000000000L;

		// Everything is static: the base constructor calls OnEventSourceCreated before a field initializer of this class would have run.
		static readonly ConcurrentQueue<Row> Rows = new();
		static readonly object Gate = new();
		static readonly Row[] Stop = new Row[StopCapacity];
		static GcPhaseTapDev instance;
		static int queued;
		static int stopCount;
		static bool inStop;
		static long lastStatsUs;

		/// <summary>Starts the one listener of the process, or empties the queue of an earlier game.</summary>
		public static void Start()
		{
			lock (Gate)
			{
				while (Rows.TryDequeue(out _))
					Interlocked.Decrement(ref queued);

				instance ??= new GcPhaseTapDev();
			}
		}

		public static bool TryTake(out Row row)
		{
			if (!Rows.TryDequeue(out row))
				return false;

			Interlocked.Decrement(ref queued);
			return true;
		}

		protected override void OnEventSourceCreated(EventSource eventSource)
		{
			if (eventSource.Name == Provider)
				EnableEvents(eventSource, EventLevel.Informational, (EventKeywords)0x1);
		}

		protected override void OnEventWritten(EventWrittenEventArgs eventData)
		{
			var id = eventData.EventId;
			if (id != 9 && id != 8 && id != 7 && id != 3 && id != 1 && id != 2 && id != 4)
				return;

			var row = new Row
			{
				Id = id,
				Name = eventData.EventName ?? "",
				UtcUs = (eventData.TimeStamp.ToUniversalTime().Ticks - UnixEpochTicks) / 10,
				Thread = eventData.OSThreadId,
				StopUs = -1,
			};

			lock (Gate)
			{
				switch (id)
				{
					case 9:
						inStop = true;
						stopCount = 0;
						Keep(row, eventData);
						break;

					case 8:
					case 7:
					case 1:
					case 2:
						if (inStop)
							Keep(row, eventData);
						break;

					case 3:
						if (inStop)
						{
							Keep(row, eventData);
							var length = row.UtcUs - Stop[0].UtcUs;
							if (length >= LongStopUs)
							{
								for (var i = 0; i < stopCount; i++)
								{
									Stop[i].StopUs = length;
									Put(Stop[i]);
								}
							}
						}

						inStop = false;
						stopCount = 0;
						break;

					case 4:
						if (row.UtcUs - lastStatsUs >= StatsEveryUs)
						{
							lastStatsUs = row.UtcUs;
							row.Data = Data(eventData);
							Put(row);
						}

						break;
				}
			}
		}

		// The events of the stop that is open. A stop with more events than the buffer holds keeps its first ones.
		static void Keep(Row row, EventWrittenEventArgs eventData)
		{
			if (stopCount >= StopCapacity)
				return;

			row.Data = Data(eventData);
			Stop[stopCount++] = row;
		}

		static void Put(Row row)
		{
			if (Volatile.Read(ref queued) >= MaxQueued)
				return;

			Interlocked.Increment(ref queued);
			Rows.Enqueue(row);
		}

		// Every payload field as name=value, an array as its elements with '|' between them. No assumption on the shape the runtime hands over.
		static string Data(EventWrittenEventArgs eventData)
		{
			var names = eventData.PayloadNames;
			var values = eventData.Payload;
			if (values == null || values.Count == 0)
				return "";

			var text = new StringBuilder();
			for (var i = 0; i < values.Count && text.Length < MaxData; i++)
			{
				if (text.Length > 0)
					text.Append(';');

				text.Append(names != null && i < names.Count ? names[i] : "f" + i.ToString(CultureInfo.InvariantCulture)).Append('=');
				var value = values[i];
				if (value is IEnumerable list && value is not string)
				{
					var first = true;
					foreach (var item in list)
					{
						if (!first)
							text.Append('|');

						first = false;
						text.Append(Convert.ToString(item, CultureInfo.InvariantCulture));
						if (text.Length >= MaxData)
							break;
					}
				}
				else
					text.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
			}

			return text.Length > MaxData ? text.ToString(0, MaxData) : text.ToString();
		}
	}
}
