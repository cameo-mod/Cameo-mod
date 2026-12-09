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

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// ARMY-LIVE-01 (triage d82c1e94 row 1: keep the arbiter, make its upstream visible). Slice A: the leader's TeamLeadPublish says why it opened no
	/// order. One change-only decision row per new reason or blob/bar count; free when the decision log is off (the first test) or the row is off.
	/// </summary>
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateAlPublishWhy;
		string alPublishWhyLast;

		internal bool ArmyLivePublishWhyOn => Info.ArmyLivePublishWhy && !IsTraitDisabled && !ablateAlPublishWhy.Off(Player, AblationIds.ArmyLivePublishWhy);

		/// <summary>Slice A: one tl_publish row. <paramref name="why"/> = the refusal ("published" when an order opened); -1 = not measured at that return.</summary>
		void ArmyLivePublishWhy(string why, int now, int blobUnits = -1, long blobValue = -1, int barUnits = -1, long barValue = -1)
		{
			if (!DecisionLogOn || !ArmyLivePublishWhyOn)
				return;

			var key = why + ":" + blobUnits + ":" + blobValue + ":" + barUnits + ":" + barValue;
			if (key == alPublishWhyLast)
				return;

			alPublishWhyLast = key;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "tl_publish")
				.Str("reason", why)
				.Int("blob_units", blobUnits)
				.Long("blob_value", blobValue)
				.Int("bar_units", barUnits)
				.Long("bar_value", barValue));
		}
	}
}
