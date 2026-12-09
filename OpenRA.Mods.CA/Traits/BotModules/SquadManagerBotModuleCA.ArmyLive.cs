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
		int alPublishWhyTick;
		int alPublishWhyRows;

		// Folded from Haiku 367cc6171 (ARMY-LIVE-01a): the same reason again only after this heartbeat, and at most this many rows per module.
		const int AlPublishWhyHeartbeatTicks = 300;
		const int AlPublishWhyMaxRows = 2000;

		internal bool ArmyLivePublishWhyOn => Info.ArmyLivePublishWhy && !IsTraitDisabled && !ablateAlPublishWhy.Off(Player, AblationIds.ArmyLivePublishWhy);

		/// <summary>Slice A: one tl_publish row. <paramref name="why"/> = the refusal ("published" when an order opened); -1 = not measured at that return.
		/// A new reason is written at once; the same reason again after <see cref="AlPublishWhyHeartbeatTicks"/>; never more than <see cref="AlPublishWhyMaxRows"/> rows.</summary>
		void ArmyLivePublishWhy(string why, int now, int blobUnits = -1, long blobValue = -1, int barUnits = -1, long barValue = -1)
		{
			if (!DecisionLogOn || !ArmyLivePublishWhyOn)
				return;

			if (alPublishWhyRows >= AlPublishWhyMaxRows || (why == alPublishWhyLast && now - alPublishWhyTick < AlPublishWhyHeartbeatTicks))
				return;

			alPublishWhyLast = why;
			alPublishWhyTick = now;
			alPublishWhyRows++;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, ModuleId)
				.Int("seat", DecisionSeat)
				.Str("topic", "tl_publish")
				.Str("reason", why)
				.Int("blob_units", blobUnits)
				.Long("blob_value", blobValue)
				.Int("bar_units", barUnits)
				.Long("bar_value", barValue)
				.Int("floor_units", Info.TeamLeadJoinMinUnits));
		}
	}
}
