#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	internal sealed class PowerBeforeDrain01AHold
	{
		internal const int LimitTicks = 750;
		int started = -1;
		bool firstIssued;
		int lastRetry = -1;

		// Reset only when the shortage ends, a plant really becomes visible in
		// this queue, or there is no queueable candidate. A timeout does not
		// immediately start another hold episode on the next visit.
		internal void Observe(bool shortage, bool candidateAvailable, bool plantVisible)
		{
			if (shortage && candidateAvailable && !plantVisible)
				return;

			started = -1;
			firstIssued = false;
			lastRetry = -1;
		}

		internal bool Hold(int now)
		{
			if (started < 0)
				started = now;

			return (long)now - started < LimitTicks;
		}

		internal bool MayIssue(int now)
		{
			if (!firstIssued)
				return true;

			// Keep the first deadline. Further lost orders retry without reopening the hold.
			var since = lastRetry >= 0 ? lastRetry : started;
			return since >= 0 && (long)now - since >= LimitTicks;
		}

		internal void NoteIssue(int now)
		{
			if (!firstIssued)
				firstIssued = true;
			else
				lastRetry = now;
		}
	}
}
