// SPDX-License-Identifier: GPL-3.0-or-later
#if CAMEO_DEV_LOGGING
using System;
using System.Runtime.CompilerServices;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCA
	{
		// Shared by seats, weak by order. No squad, actor, manager or world is retained.
		sealed class BluffWindow
		{
			public bool Written;
			public int Priority;
			public int Samples;
			public int ReadyTick = -1;
			public int ReadyOwner = -1;
			public BluffSample Best;
		}

		readonly record struct BluffSample(int Tick, int Seat, uint Leader, bool Free, string Source,
			uint Main, CPos MainCell, uint Raid, CPos RaidCell, CPos Rally, CPos? Axis, int Enemy,
			int MainSide, int RaidSide, bool Safe, long Value, long Army, long Raiding, int Units, long Arrived,
			int Contact, int Eta, int Wait, string Blocker);

		static readonly ConditionalWeakTable<TeamLeadOrder, BluffWindow> BluffWindows = new();
		int bluffArmyTick = -1;
		long bluffArmy;
		long bluffRaiding;
		int bluffFocus = -1;
		int bluffFocusTick = -1;
		CPos? bluffAxis;

		public static int BluffSide(CPos origin, CPos axis, CPos target) =>
			Math.Sign((long)(axis.X - origin.X) * (target.Y - origin.Y) - (long)(axis.Y - origin.Y) * (target.X - origin.X));

		// Geometry-only timing proxy at 64 world units/tick. Never a path or an executable plan.
		static int BluffTravel(CPos a, CPos b) => (int)Math.Ceiling(16 * Math.Sqrt((double)(a - b).LengthSquared));

		void BluffReady(int now)
		{
			if (teamLeadTeam?.Order is not { Pushed: false, Cancelled: false, GatherOnly: false } order)
				return;

			var window = BluffWindows.GetValue(order, static _ => new BluffWindow());
			if (window.ReadyTick >= 0 || window.Written)
				return;

			window.ReadyTick = now;
			window.ReadyOwner = DecisionSeat;
		}

		void BluffGate(SquadCA squad, Actor source, CPos to, long value, bool safe)
		{
			if (!DecisionLogOn || teamLeadTeam?.Order is not { Pushed: false, Cancelled: false, GatherOnly: false })
				return;

			var id = squad.Target.Type == TargetType.FrozenActor ? squad.Target.FrozenActor?.ID ?? 0u :
				squad.Target.Type == TargetType.Actor ? squad.Target.Actor?.ActorID ?? 0u : 0u;
			BluffOffer(squad, source.ActorID, id, to, value, safe, BluffTravel(source.Location, to),
				squad.RaidGateSafe == null ? null : squad.RaidGateEnemyStart, "gate");
		}

		void BluffOffer(SquadCA squad, uint leader, uint raid, CPos to, long value, bool safe, int eta, CPos? lane, string source)
		{
			var team = teamLeadTeam;
			if (!DecisionLogOn || team?.Order is not { Pushed: false, Cancelled: false, GatherOnly: false } order)
				return;

			var window = BluffWindows.GetValue(order, static _ => new BluffWindow());
			if (window.Written)
				return;

			window.Samples++;
			var now = World.WorldTick;
			var rally = World.Map.CellContaining(order.Rally);
			var main = World.Map.CellContaining(order.Target);
			var focused = team.FocusHasTarget && team.FocusEvalTick == bluffFocusTick && team.FocusSeat == bluffFocus && order.TargetActorId == team.FocusTargetId && bluffAxis.HasValue;
			var axis = focused ? bluffAxis : lane;
			var side = axis.HasValue ? BluffSide(rally, axis.Value, main) : 0;
			var other = axis.HasValue ? BluffSide(rally, axis.Value, to) : 0;
			var free = RaidSquadQuiet(squad) && !order.AllIn && (source == "package" || !Info.TeamLeadRaiderRecallEnabled || now < Info.LateEscalationStartTick);
			var contact = Math.Max(now, order.IssueTick + Info.TeamLeadGatherMinTicks) + Info.TeamPushSyncLeadTicks + BluffTravel(rally, main);
			var wait = contact - 100 - eta - now;
			var why = !free ? "duty_or_recall" : !safe ? "unsafe" : raid == 0 || order.TargetActorId == 0 ? "target_unknown"
				: !axis.HasValue ? "axis_unknown" : side * other != -1 ? "not_opposite"
				: (main - to).LengthSquared < 144 ? "too_close" : eta <= 0 ? "eta_unknown"
				: wait < 0 ? "late" : wait > 500 ? "early" : "timed";
			var priority = why switch
			{
				"duty_or_recall" => 1,
				"unsafe" => 2,
				"target_unknown" => 3,
				"axis_unknown" => 4,
				"not_opposite" => 5,
				"too_close" => 6,
				"eta_unknown" => 7,
				"timed" => 9,
				_ => 8
			};

			if (priority <= window.Priority)
				return;

			var arrived = order.ArrivedTotals();
			window.Priority = priority;
			window.Best = new BluffSample(now, DecisionSeat, leader, free, source, order.TargetActorId, main, raid, to,
				rally, axis, focused ? bluffFocus : -1, side, other, safe, value, bluffArmyTick == now ? bluffArmy : -1,
				bluffArmyTick == now ? bluffRaiding : -1, arrived.Units, arrived.Value, contact, eta, wait, why);
		}

		void BluffClose(TeamLeadOrder order, string reason, int now, int units = -1, int value = -1)
		{
			if (!DecisionLogOn || order == null || order.GatherOnly)
				return;

			var window = BluffWindows.GetValue(order, static _ => new BluffWindow());
			if (window.Written)
				return;

			window.Written = true;
			var b = window.Best;
			var have = window.Priority > 0;
			var changed = have && (order.TargetActorId != b.Main || World.Map.CellContaining(order.Target) != b.MainCell);
			var why = !have ? (window.ReadyTick >= 0 ? "ready_without_offer" : "no_offer") : changed ? "retargeted" : b.Blocker != "timed" ? b.Blocker :
				units < 1 || value < 1 ? "bars_unknown" : b.Units < units || b.Arrived < value ? "below_bars" :
				b.Army <= 0 || b.Raiding < b.Value ? "cap_unknown" : b.Raiding * 4 > b.Army ? "cap" : "exit_unverified";
			var main = have ? b.MainCell : World.Map.CellContaining(order.Target);
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, ModuleId)
				.Int("seat", DecisionSeat).Str("topic", "bluff_shadow").Str("team_leader", order.LeaderKey ?? "unknown")
				.Int("seq", order.Seq).Int("generation", order.IssueTick).Int("samples", window.Samples)
				.Int("first_ready_tick", window.ReadyTick).Int("first_ready_owner", window.ReadyOwner)
				.Int("sample_tick", have ? b.Tick : -1).Int("owner", have ? b.Seat : -1).Long("leader", b.Leader)
				.Str("source", b.Source ?? "none").Str("free_raid", !have ? (window.ReadyTick >= 0 ? "yes" : "unknown") : b.Free ? "yes" : "no")
				.Int("excluded_from_main", !have ? -1 : b.Free ? 1 : 0)
				.Long("main_id", have ? b.Main : order.TargetActorId).Int("main_x", main.X).Int("main_y", main.Y)
				.Long("raid_id", b.Raid).Int("raid_x", have ? b.RaidCell.X : -1).Int("raid_y", have ? b.RaidCell.Y : -1)
				.Str("axis_source", !b.Axis.HasValue ? "unknown" : b.Enemy < 0 ? "lane_start" : "known_centroid").Int("enemy_player_actor", have ? b.Enemy : -1).Int("axis_x", b.Axis?.X ?? -1).Int("axis_y", b.Axis?.Y ?? -1)
				.Int("rally_x", have ? b.Rally.X : -1).Int("rally_y", have ? b.Rally.Y : -1)
				.Int("main_side", b.MainSide).Int("raid_side", b.RaidSide).Int("opposite", !b.Axis.HasValue ? -1 : b.MainSide * b.RaidSide == -1 ? 1 : 0)
				.Int("route", !have ? -1 : b.Safe ? 1 : 0).Int("exit", -1)
				.Long("package", have ? b.Value : -1).Long("raiding", have ? b.Raiding : -1).Long("army", have ? b.Army : -1)
				.Int("main_units", have ? b.Units : -1).Long("main_value", have ? b.Arrived : -1).Int("bar_units", units).Int("bar_value", value)
				.Int("planned_contact_tick", have ? b.Contact : -1).Int("raid_eta", have ? b.Eta : -1)
				.Long("departure", have ? (long)b.Contact - 100 - b.Eta : -1).Int("wait_ticks", have ? b.Wait : -1)
				.Int("timing_proxy", !have || b.Blocker.EndsWith("unknown", StringComparison.Ordinal) ? -1 : !changed && b.Blocker == "timed" ? 1 : 0)
				.Int("feasible", !have || why.EndsWith("unknown", StringComparison.Ordinal) || why == "exit_unverified" ? -1 : 0)
				.Str("blocker", why).Int("push_tick", order.PushTick).Str("terminal", reason));
		}
	}
}
#endif
