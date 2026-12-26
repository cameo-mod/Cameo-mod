#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string RaidLaunch = "raid_launch_01";
	}

	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("RAID-LAUNCH-01: a repeated raid leaves as a small group after a short wait instead of waiting for its full value, gives its units back sooner when it cannot leave, ",
			"keeps its route plan when the target moves a little, and leaves the map-edge route for a straight one when the edge is blocked or the plan takes too long. ",
			"Every cell of a route still has to be explored, not lethal and under the threat bar. Needs SneakRaidsMore.")]
		public readonly bool RaidLaunchQuick = false;
	}

	/// <summary>
	/// RAID-LAUNCH-01: the rules of the launch, all pure. 12-bot game of 2026-12-25 (d83f02a3): 187 raids formed and 2 left. 107 ended while forming (form_timeout) and
	/// 74 found no route; of the strike route answers 123 were Overrun (the search passed its cell limit) and 2 were Found. A moving target began the plan again at
	/// every look, and the edge route ended at the same blocked point for different targets.
	/// </summary>
	public static class RaidLaunchCA
	{
		public const string QuickMinKnob = "raid.quick_min_units";
		public const int QuickMinPrior = 2;
		public const int QuickMinMin = 2;
		public const int QuickMinMax = 5;

		public const string QuickTicksKnob = "raid.quick_form_ticks";
		public const int QuickTicksPrior = 250;
		public const int QuickTicksMin = 75;
		public const int QuickTicksMax = 1500;

		public const string HoldKnob = "raid.form_hold_ticks";
		public const int HoldPrior = 900;
		public const int HoldMin = 300;
		public const int HoldMax = 3000;

		public const string DriftKnob = "raid.goal_drift_cells";
		public const int DriftPrior = 12;
		public const int DriftMin = 4;
		public const int DriftMax = 30;

		public const string PlanTicksKnob = "raid.route_plan_ticks";
		public const int PlanTicksPrior = 600;
		public const int PlanTicksMin = 200;
		public const int PlanTicksMax = 3000;

		/// <summary>The group leaves with the units it has: it has the small minimum and has formed for the short wait.</summary>
		public static bool Quick(int waited, int units, int ticks, int minimum) => units >= minimum && waited >= ticks;

		/// <summary>The target moved so little that the route planned so far still leads to it. Only the last leg needs the exact cell.</summary>
		public static bool SameGoal(int dx, int dy, int cells) => (long)dx * dx + (long)dy * dy <= (long)cells * cells;

		/// <summary>Whether a strike route may leave the map-edge route now: once per plan, and only while edge points are left.</summary>
		public static bool MayLeaveEdge(bool on, bool strike, bool left, int via, int edgePoints) => on && strike && !left && via < edgePoints;

		/// <summary>The plan has taken longer than its time.</summary>
		public static bool Late(int waited, int limit) => waited > limit;
	}

	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateRaidLaunch;
		bool RaidLaunchOn => Info.RaidLaunchQuick && MoreRaidsOn && !ablateRaidLaunch.Off(Player, AblationIds.RaidLaunch);

		sealed partial class TankSneakPlay
		{
			int planStart;
			bool planCut;
			int quickSaidAt = -1;
			int quickOffAt = -1;

			/// <summary>True = the forming group leaves with the units it has. Asked only when the full size is not there. One "quick" row per raid.</summary>
			bool QuickLaunch(int now, int count)
			{
				if (!m.RaidLaunchOn || quickOffAt == startTick || !RaidLaunchCA.Quick(now - startTick, count,
					Knob(RaidLaunchCA.QuickTicksKnob, RaidLaunchCA.QuickTicksPrior, RaidLaunchCA.QuickTicksMin, RaidLaunchCA.QuickTicksMax),
					Knob(RaidLaunchCA.QuickMinKnob, RaidLaunchCA.QuickMinPrior, RaidLaunchCA.QuickMinMin, RaidLaunchCA.QuickMinMax)))
					return false;

				if (quickSaidAt != startTick)
				{
					quickSaidAt = startTick;
					Report("quick", "none");
				}

				return true;
			}

			/// <summary>
			/// A small group is due to leave and has no target it may attack (its threat ceiling follows its value). True = it goes on forming to its full size,
			/// as before this row; the quick rule is off for the rest of this raid. A full group ends the raid as before.
			/// </summary>
			bool GrowInsteadOfEnd(bool full)
			{
				if (full || !m.RaidLaunchOn || quickOffAt == startTick)
					return false;

				quickOffAt = startTick;
				readyTick = -1;
				Report("quick", "none", "no_target_grow");
				return true;
			}

			/// <summary>How long a group that cannot leave holds its units. Off = the form timeout, as before.</summary>
			int FormHoldTicks => m.RaidLaunchOn
				? Knob(RaidLaunchCA.HoldKnob, RaidLaunchCA.HoldPrior, RaidLaunchCA.HoldMin, RaidLaunchCA.HoldMax)
				: m.Info.TankSneakFormTimeoutTicks;

			/// <summary>The plan in work still fits this request. A strike keeps its plan when only the target moved a little.</summary>
			bool SamePlan((uint Leader, CPos Goal, int Reach, bool Attack, bool Arc) key) =>
				planKey == key || (m.RaidLaunchOn && key.Attack && planKey.Attack && planKey.Leader == key.Leader && planKey.Arc == key.Arc
					&& RaidLaunchCA.SameGoal(planKey.Goal.X - key.Goal.X, planKey.Goal.Y - key.Goal.Y,
						Knob(RaidLaunchCA.DriftKnob, RaidLaunchCA.DriftPrior, RaidLaunchCA.DriftMin, RaidLaunchCA.DriftMax)));

			void BeginPlanClock(int now)
			{
				planStart = now;
				planCut = false;
			}

			/// <summary>A strike plan that has taken too long drops the rest of the edge route and goes straight from where it is.</summary>
			void LeaveEdgeWhenLate(int now, bool strike)
			{
				if (RaidLaunchCA.MayLeaveEdge(m.RaidLaunchOn, strike, planCut, via, corridor.Count) && RaidLaunchCA.Late(now - planStart,
					Knob(RaidLaunchCA.PlanTicksKnob, RaidLaunchCA.PlanTicksPrior, RaidLaunchCA.PlanTicksMin, RaidLaunchCA.PlanTicksMax)))
				{
					planCut = true;
					via = corridor.Count;
				}
			}

			/// <summary>A leg of the edge route found no way. True = the plan goes on straight from this point; the legs found so far are kept.</summary>
			bool LeaveEdge(bool strike)
			{
				if (!RaidLaunchCA.MayLeaveEdge(m.RaidLaunchOn, strike, planCut, via, corridor.Count))
					return false;

				planCut = true;
				via = corridor.Count;
				return true;
			}
		}
	}
}
