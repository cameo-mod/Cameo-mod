#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

// MCV-ROUTE-COMMIT-01 (row mcv_route_commit_01; SECOND_YARD_TRACE E7DD0EDA; USER: the MCV never wanders, one goal and no flip-flop).
// Proven from debug.log of games 3dc39282 and ccd4c904 (7 of 7 mcv_deploy_fail rows): an en-route abort (MS-3) at tick T makes the manager ask
// McvPlanRevoked. That probe runs a full armed answer, so the next field is noted as a hand-out at T, but the manager only sends a Stop. The MCV
// stops, the manager orders the new field at its next scan with an idle MCV (T+44 in every case), and the guard pass at T+52 sees an idle MCV
// 52 ticks after "the hand-out": idle_past_grace. The field is parked, the breaker counts, and the MCV gets a third field 12 ticks later.
// The order was 8 ticks old. With the row on, the idle clock of a hand-out starts at the manager's Ordered receipt for that site. A hand-out
// that was never ordered still fails, later: after the grace plus three manager scans (decay-or-exit rule: no wait without an end).
// It orders nothing, searches no path and holds no field. Off = the clock runs from the first ask.
using System;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class ExpansionPlannerBotModule
	{
		/// <summary>MCV-ROUTE-COMMIT-01 (pure): when a hand-out's idle clock starts, and when an idle MCV has failed it.</summary>
		public static class McvRouteCommit
		{
			/// <summary>Manager scans an asked-for hand-out may wait for its order before an idle MCV counts as failed.</summary>
			public const int UnorderedScans = 3;

			/// <summary>The receipt is the manager's first order for the site the hand-out names: the clock starts now.</summary>
			public static bool StartsClock(bool alreadyOrdered, BotMcvPlanOutcome outcome, CPos? planCell, CPos handoutCentre) =>
				!alreadyOrdered && outcome == BotMcvPlanOutcome.Ordered && planCell.HasValue && planCell.Value == handoutCentre;

			/// <summary>
			/// An ordered hand-out fails as before (idle, alive, past the grace, counted from the order). One that was only asked for fails
			/// <see cref="UnorderedScans"/> manager scans later, counted from the ask.
			/// </summary>
			public static bool IsFailure(int clockTick, int now, bool idle, bool alive, bool ordered, int scanTicks) =>
				idle && alive && (long)now - clockTick >= McvDeployFailure.DeployGraceTicks + (ordered ? 0L : (long)UnorderedScans * Math.Max(0, scanTicks));
		}

		AblationLatch ablateMcvRouteCommit;
		int mcvRouteCommitScanTicks = -1;

		bool McvRouteCommitOn => Info.McvRouteCommit && McvSingleIssuerArmed && !ablateMcvRouteCommit.Off(player, AblationIds.McvRouteCommit01);

		/// <summary>The manager's receipt for an MCV plan: the first Ordered one for the pending site starts that hand-out's idle clock. No state change otherwise.</summary>
		void McvRouteCommitReceipt(uint id, in BotMcvPlan plan, BotMcvPlanOutcome outcome)
		{
			if (!mcvPending.TryGetValue(id, out var pending) || !McvRouteCommit.StartsClock(pending.Ordered, outcome, plan.Cell, pending.Center) || !McvRouteCommitOn)
				return;

#if CAMEO_DEV_LOGGING
			if (CameoTelemetry.Enabled(world))
				Log.Write("debug", $"AI ({player.ClientIndex}): MCV-ROUTE-COMMIT-01 MCV {id} field {pending.Field} at {pending.Center}: ordered at tick {world.WorldTick}, asked at {pending.IssueTick}");
#endif
			pending.Ordered = true;
			pending.IssueTick = world.WorldTick;
		}

		/// <summary>The failed-deploy test of the guard's idle branch. Row off = MCV-DEPLOY-FAIL-01's own test, unchanged.</summary>
		bool McvHandoutFailed(McvPendingHandout pending, Actor mcv, int now)
		{
			var alive = !mcv.IsDead && mcv.IsInWorld;
			if (!McvRouteCommitOn)
				return McvDeployFailure.IsFailure(pending.IssueTick, now, mcv.IsIdle, alive);

			return McvRouteCommit.IsFailure(pending.IssueTick, now, mcv.IsIdle, alive, pending.Ordered, McvRouteCommitScanTicks());
		}

		/// <summary>The manager's scan interval from its own yaml value, read once (rules do not change in a match); 0 until a manager is found.</summary>
		int McvRouteCommitScanTicks()
		{
			if (mcvRouteCommitScanTicks >= 0)
				return mcvRouteCommitScanTicks;

			var scan = 0;
			foreach (var manager in player.PlayerActor.TraitsImplementing<McvExpansionManagerBotModule>())
				scan = Math.Max(scan, manager.Info.ScanForNewMcvInterval);

			if (scan > 0)
				mcvRouteCommitScanTicks = scan;

			return scan;
		}
	}
}
