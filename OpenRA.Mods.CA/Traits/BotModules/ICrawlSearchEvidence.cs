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
namespace OpenRA.Mods.CA.Traits
{
	// Passive observer of existing paid-placement searches. No probe or second placement test.
	public interface ICrawlSearchEvidence
	{
		void ObservePlacementSearch(string item, CPos aim, BaseBuilderQueueEvalCA.CrawlSearchStats stats, long bytes);
	}
}
#endif
