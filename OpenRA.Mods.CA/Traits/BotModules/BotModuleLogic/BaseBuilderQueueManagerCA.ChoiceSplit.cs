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
	// PERF-CHOICE-SPLIT-01 (record only): the parts of the planner's queue choice that the BB-SPIKE-SPLIT part=queue row reports.
	// Outside the DEV-only file because the marks in TickQueuePlanned name it; a release build compiles no mark.
	enum BbChoicePart
	{
		Rest,
		List,
		Snapshot,
		Plan,
		Rescue,
		Observers
	}

	partial class BaseBuilderQueueManagerCA
	{
		// The planner's parts follow each other in one method, so a mark ends the part before it; the Choice scope around them ends the last one on
		// every return. A step nested in a part (site search, ranking, placement check) keeps its own time and gives the clock back to that part.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void ChoicePart(BbChoicePart part)
		{
#if CAMEO_DEV_LOGGING
			baseBuilder.BbSpikeActive?.PlanMark(0); // DEFENCE-CHOICE-SPLIT-01: every part starts outside the planner's stages
			baseBuilder.BbSpikeActive?.LeaveStep(part switch
			{
				BbChoicePart.List => BbStep.ChoiceList,
				BbChoicePart.Snapshot => BbStep.ChoiceSnapshot,
				BbChoicePart.Plan => BbStep.ChoicePlan,
				BbChoicePart.Rescue => BbStep.ChoiceRescue,
				BbChoicePart.Observers => BbStep.ChoiceObservers,
				_ => BbStep.Choice
			});
#endif
		}
	}
}
