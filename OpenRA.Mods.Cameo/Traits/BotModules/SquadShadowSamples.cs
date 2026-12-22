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

#if CAMEO_DEV_LOGGING
using System.Runtime.CompilerServices;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	internal struct SquadShadowAccounting
	{
		internal long All { get; private set; }
		internal long Emergency { get; private set; }
		internal long Parting { get; private set; }
		internal long NotReady { get; private set; }
		internal long BeforeReady { get; private set; }
		internal long Eligible { get; private set; }
		internal int? FirstReadyTick { get; private set; }

		internal void Enqueue() => All++;

		internal void NoteReady(bool ready, int tick)
		{
			if (ready)
				FirstReadyTick ??= tick;
		}

		internal bool Classify(bool emergency, bool parting, bool ready, int tick)
		{
			NoteReady(ready, tick);
			if (FirstReadyTick == null)
				BeforeReady++;

			if (emergency)
				Emergency++;
			else if (parting)
				Parting++;
			else if (!ready)
				NotReady++;
			else
			{
				Eligible++;
				return true;
			}

			return false;
		}
	}

	internal struct SquadShadowCounts
	{
		internal long Normal;
		internal long UnderFire;

		internal void Count(bool underFire)
		{
			if (underFire)
				UnderFire++;
			else
				Normal++;
		}
	}

	internal sealed class SquadShadowSamples
	{
		const int Limit = 16;

		// The first hit creates the buffer. Its budget is shared by every bot seat in the world.
		static readonly ConditionalWeakTable<World, SquadShadowSamples> SamplesByWorld = new();

		internal readonly record struct Hit(uint Seat, int Tick, string Issuer, string Order,
			int Members, int MissingStamps, bool UnderFire, string Outcome);

		readonly Hit[] hits = new Hit[Limit];
		readonly object[] nodes = new object[Limit];
		int pending;
		internal int Count { get; private set; }

		internal static SquadShadowSamples For(World world) => SamplesByWorld.GetValue(world, static _ => new());

		internal int Reserve(uint seat, int tick, string issuer, string order, int members, int missing, bool underFire)
		{
			if (Count == Limit)
				return -1;

			var index = Count++;
			hits[index] = new(seat, tick, issuer, order, members, missing, underFire, "pending_at_end");
			return index;
		}

		internal Hit At(int index) => hits[index];

		internal void Bind(int index, object node)
		{
			nodes[index] = node;
			pending++;
		}

		int Find(object node)
		{
			if (node == null || pending == 0)
				return -1;

			for (var i = 0; i < Count; i++)
				if (ReferenceEquals(nodes[i], node))
					return i;

			return -1;
		}

		internal void Rebind(object prior, object node)
		{
			var index = Find(prior);
			if (index >= 0)
				nodes[index] = node;
		}

		internal void Complete(object node, string outcome)
		{
			var index = Find(node);
			if (index < 0)
				return;

			hits[index] = hits[index] with { Outcome = outcome };
			nodes[index] = null;
			pending--;
		}
	}
}
#endif
