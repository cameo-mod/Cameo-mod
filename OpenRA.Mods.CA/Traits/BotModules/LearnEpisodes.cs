#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	// Observation only. Store a value snapshot, never a live actor. Each slot belongs
	// to one knob at decision time and is consumed at most once.
	public sealed class LearnEpisodes<T> where T : unmanaged
	{
		public sealed class Channel
		{
			internal readonly LearnKnob Knob;
			internal bool Observed, Invalid;
			internal int Rejected, OpenCount;
			public long Censored => (long)Rejected + OpenCount + (Invalid ? (long)Knob.RaiseCount + Knob.LowerCount : 0);

			internal Channel(LearnSignalSet set, string name, int floor)
			{
				Knob = set.Declare(name, floor, () => Observed && !Invalid);
			}

			public void Observe(bool enabled)
			{
				Observed |= enabled;
				Invalid |= !enabled;
			}

			public void Reject() => Rejected = LearnRule.Add(Rejected, 1);
		}

		const int Limit = 64;
		readonly LearnSignalSet signals = new();
		readonly List<Channel> channels = new();
		readonly Dictionary<long, (Channel Owner, int Start, long Deadline, T Facts)> pending = new();
		readonly List<long> expired = new(Limit);

		public Channel Register(string name, int floor)
		{
			var channel = new Channel(signals, name, floor);
			channels.Add(channel);
			return channel;
		}

		public void Expire(long tick)
		{
			expired.Clear();
			foreach (var pair in pending)
				if (tick > pair.Value.Deadline)
					expired.Add(pair.Key);

			foreach (var id in expired)
				Close(id, tick, 0);
		}

		public void Start(long id, Channel owner, int tick, long deadline, T facts)
		{
			Close(id, tick, 0);
			if (pending.Count == Limit)
				Expire(tick);

			if (owner.Invalid || !owner.Observed || deadline < tick || pending.Count == Limit)
			{
				owner.Reject();
				return;
			}

			pending.Add(id, (owner, tick, deadline, facts));
			owner.OpenCount++;
		}

		public bool TryRead(long id, out int start, out T facts)
		{
			var found = pending.TryGetValue(id, out var item);
			start = item.Start;
			facts = item.Facts;
			return found;
		}

		public void Close(long id, long tick, int sign)
		{
			if (!pending.Remove(id, out var item))
				return;

			var owner = item.Owner;
			owner.OpenCount--;
			if (owner.Invalid || tick < item.Start || tick > item.Deadline || (sign != 1 && sign != -1))
				owner.Reject();
			else if (owner.Knob.RaiseCount >= LearnRule.CounterCap || owner.Knob.LowerCount >= LearnRule.CounterCap)
			{
				owner.Reject();
				owner.Observe(false);
			}
			else if (sign > 0)
				owner.Knob.Raise();
			else
				owner.Knob.Lower();
		}

		public void Collect(in LearnGameEnd end, ICollection<LearnSignal> into, string seat)
		{
			signals.Collect(end, into);
			if (seat == null)
				return;

			foreach (var c in channels)
				if (c.Observed)
					Log.Write("debug", $"M9-03 seat={seat} tick={end.Ticks} knob={c.Knob.Name} raised={(c.Invalid ? 0 : c.Knob.RaiseCount)} lowered={(c.Invalid ? 0 : c.Knob.LowerCount)} censored={c.Censored} invalid={c.Invalid}");
		}
	}
}
#endif
