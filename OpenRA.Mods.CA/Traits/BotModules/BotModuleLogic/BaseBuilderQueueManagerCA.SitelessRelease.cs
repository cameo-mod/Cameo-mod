#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System.Collections.Generic;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// REF-SITELESS-01 (Orchestrator ruling B', 2026-12-19): a READY refinery past its learned window with no legal cell is cancelled and refunded, the
	// release a human can do (USER: never cancel while there is build space; here the whole-map search found none for the whole window). The release is not
	// the sec 3.6 certificate, and the NO-CANCEL gate still applies. The refinery type is not asked for again until the window ends.
	public partial class BaseBuilderQueueManagerCA
	{
		// Refinery type -> the tick until which the queue does not ask for it again after a release.
		readonly Dictionary<string, int> sitelessReleaseUntil = new();

		// Cancels the READY refinery for the siteless reason. False when the live state has a candidate or the NO-CANCEL gate refuses (nothing is cancelled).
		internal bool EpisodeSitelessRelease(IBot bot, ProductionQueue queue, ProductionItem item, int window, bool noCandidatesAfterHold)
		{
			if (!NoCancelGatesCA.MayRelease(NoCancelRowOn, item.Done, noCandidatesAfterHold))
				return false;

			baseBuilder.TraceNoCancel(NoCancelRowOn, "CANCEL-UNPLACEABLE", 8, item.Item, queue.Actor);
			var cancelTarget = BaseBuilderQueueEvalCA.CancelBindTarget(queue.AllQueued(), i => i.Item, item.Item, item);
			NotePendingTerminal(queue, cancelTarget, item.Item, BotQueueTransitionKind.Cancelled,
				BotQueueTransitionReason.NoRefinerySite, BotQueueCancellationClass.Production);
			bot.QueueOrder(Order.CancelProduction(queue.Actor, item.Item, 1));
			EmitQueueTransition(queue, queue.Actor, item, item.Item, QueueCategoryOf(item.Item),
				BotQueueTransitionKind.Cancelled, BotQueueTransitionReason.NoRefinerySite);
			sitelessReleaseUntil[item.Item] = world.WorldTick + window;
			return true;
		}

		bool SitelessReleaseBanned(string name) =>
			sitelessReleaseUntil.TryGetValue(name, out var until) && world.WorldTick < until;
	}
}
