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

namespace OpenRA.Mods.CA.Traits
{
	public interface IAirSortieObserver
	{
		bool Observing { get; }
		long Decision();
		void Strike(Actor plane, Actor target, long decision, string route, string squad, bool ready, bool automatic);
		void Return(Actor plane);
	}

	// One id for a squad's current strike objective, shared by every route revision.
	public sealed class AirSortieDecision
	{
		uint? objective;
		public long Id { get; private set; }

		public long Strike(IAirSortieObserver observer, uint target)
		{
			if (objective != target)
			{
				objective = target;
				Id = observer.Decision();
			}

			return Id;
		}

		public long For(uint? target) => objective == target ? Id : 0;

		public void Clear()
		{
			objective = null;
			Id = 0;
		}
	}

	// All credits remain provisional through the last callback in a victim tick.
	public sealed class AirSortieEvidence
	{
		int hp;
		int max;
		int tick = -1;
		int count;
		bool valid;
		bool boundary;
		bool ambiguous;
		long pending;
		public long Effective { get; private set; }
		public long Unknown { get; private set; }
		public int Revisions { get; private set; }
		public int Dropped { get; private set; }

		public static string Status(int observedTick, int maxVisitGap) =>
			observedTick >= 0 ? "observed" : maxVisitGap > 1 ? "unknown" : "not_observed";

		public bool Revise()
		{
			if (Revisions < 16)
			{
				Revisions++;
				return true;
			}

			Dropped++;
			return false;
		}

		public void Observe(int now, int current, int maximum)
		{
			if (now <= tick)
				return;

			Close(now);
			valid = maximum > 0 && current > 0 && current <= maximum;
			max = maximum;
			hp = current;
		}

		public void Hit(int now, int? damage, int post, int maximum)
		{
			Close(now);
			tick = now;
			count++;
			boundary |= post == 0 || post == maximum;
			if (!valid || !damage.HasValue || maximum != max || (boundary && count > 1)
				|| Math.Clamp((long)hp - damage.GetValueOrDefault(), 0L, (long)max) != post)
			{
				ambiguous = true;
				valid = false;
				return;
			}

			pending += Math.Max(0, hp - post);
			hp = post;
		}

		public void Close(int now, bool terminal = false)
		{
			if (count == 0 || (now <= tick && !terminal))
				return;

			if (ambiguous || now <= tick)
				Unknown += count;
			else
				Effective += pending;

			count = 0;
			pending = 0;
			boundary = ambiguous = false;
		}
	}
}
#endif
