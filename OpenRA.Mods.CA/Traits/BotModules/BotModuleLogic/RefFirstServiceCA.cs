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
	public enum FirstServiceReleaseReason
	{
		NoSite,
		ReadyDeadline,
		SavingDeadline,
	}

	public static class RefFirstServiceCA
	{
		public const int SavingTicks = 750;
		public const int SavingRetryTicks = 1500;
		public const int SiteRetryTicks = 750;

		public static bool CanLimit(bool canStart, bool cashOnly, bool queued) => canStart || cashOnly || queued;

		public static bool SavingExpired(int since, int now) => since >= 0 && (long)now - since >= SavingTicks;

		public static bool CanRetry(int until, int now) => now >= until;

		public static int RetryTicks(FirstServiceReleaseReason reason) =>
			reason == FirstServiceReleaseReason.SavingDeadline ? SavingRetryTicks : SiteRetryTicks;
	}
}
