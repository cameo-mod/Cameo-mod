#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// TEAM-WAVE-01 slice 1 (pending/TEAM_WAVE_01.md, Orchestrator rulings 2026-11-28). USER report (Hexodus): 10 bots massed an absurd blob.
	//  - team_wave_trigger: the leader's team ready test uses the WAVE-MIN bars as a floor only. The age growth of lp_age_min (a per-bot tier bar x (1 + t/30000), capped by a share of the team's eligible
	//    army) no longer ratchets the bar above that floor; the age factor moves into the need of the picked target (TEAM-CLUSTER-01).
	//  - team_wave_fallback: a ready team push with no pickable target never idles silently (the pool kept growing while nothing was published). After every other tier of the pick failed, the push is sent toward
	//    the nearest map start that no own or allied player holds (public map data, fog-safe), skipping a start the bot sees now and one that cannot be reached, least recently sent first. A DEV row says what happened.
	// Both rows are off in code and classic: with them off no line below changes the order stream.
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateTeamWaveTrigger;
		AblationLatch ablateTeamWaveFallback;
		List<(int X, int Y)> teamWaveAllStarts;
		int teamWaveLogTick = -1000;

		/// <summary>team_wave_trigger: the team ready test bars are the WAVE-MIN floor only.</summary>
		internal bool TeamWaveTriggerOn => ArmyLaunchArbiterOn && WaveMinActive && Info.TeamWaveTriggerEnabled && !ablateTeamWaveTrigger.Off(Player, AblationIds.TeamWaveTrigger);

		/// <summary>team_wave_fallback: a ready team push with no pickable target heads for the nearest likely-enemy map start.</summary>
		internal bool TeamWaveFallbackOn => ArmyLaunchArbiterOn && Info.TeamWaveFallbackEnabled && !ablateTeamWaveFallback.Off(Player, AblationIds.TeamWaveFallback);

		// Every map start, once: start positions are public map data (the lobby shows them), so this reads no enemy state. Only this raw list is cached.
		List<(int X, int Y)> TeamWaveAllStarts()
		{
			var starts = new List<(int X, int Y)>();
			foreach (var d in World.Map.ActorDefinitions)
			{
				if (d.Value.Value != "mpspawn")
					continue;

				var start = new ActorReference(d.Value.Value, d.Value).Get<LocationInit>().Value;
				starts.Add((start.X, start.Y));
			}

			return starts;
		}

		// The starts of the other players' side NOW: filtered at every use against the CURRENT own and allied homes, never cached. Backstab (BackstabGameMode) turns
		// surviving allies into enemies mid-game; a filtered set cached before that would keep their starts excluded for good (Terra FIX_STATIC 642f8cad).
		List<CPos> TeamWaveEnemyStarts()
		{
			teamWaveAllStarts ??= TeamWaveAllStarts();
			var homes = World.Players.Where(p => p == Player || Player.IsAlliedWith(p)).Select(p => (p.HomeLocation.X, p.HomeLocation.Y)).ToList();
			return TeamWaveCA.EnemyStarts(teamWaveAllStarts, homes).Select(s => new CPos(s.X, s.Y)).ToList();
		}

		bool TeamWaveFallbackTarget(int now, out WPos target, out uint actorId)
		{
			target = default;
			actorId = 0;
			var teamWaveStarts = TeamWaveEnemyStarts();
			var sample = TeamLeadHuntSample();
			var mobile = sample?.TraitOrDefault<Mobile>();
			if (mobile == null || teamWaveStarts.Count == 0)
			{
				TeamWaveRecord(now, "idle", "starts=" + teamWaveStarts.Count + " sample=" + (mobile != null ? 1 : 0));
				return false;
			}

			var homeCell = World.Map.CellContaining(AggTeamHomePos());
			var from = sample.Location;
			var candidates = new List<(bool Visible, int LastAssigned, long DistSq)>(teamWaveStarts.Count);
			foreach (var cell in teamWaveStarts)
				candidates.Add((Player.Shroud.IsVisible(cell), huntAssigned.TryGetValue(cell, out var t) ? t : -1, (cell - homeCell).LengthSquared));

			var checks = 0;
			foreach (var i in Stalemate01CA.HuntOrder(candidates))
			{
				if (++checks > Info.FinishHuntMaxChecks)
					break;

				var cell = teamWaveStarts[i];

				// An unreachable start is marked too, so it rotates behind the untried ones instead of heading every pick.
				huntAssigned[cell] = now;
				if (!mobile.PathFinder.PathExistsForLocomotor(mobile.Locomotor, from, cell))
					continue;

				target = World.Map.CenterOfCell(cell);
				TeamWaveRecord(now, "fallback", "cell=" + cell.X + "," + cell.Y + " starts=" + teamWaveStarts.Count + " checked=" + checks);
				return true;
			}

			TeamWaveRecord(now, "idle", "starts=" + teamWaveStarts.Count + " checked=" + checks + " none_reachable_or_all_visible=1");
			return false;
		}

		// DEV row (the writer is null in a release build); an idle verdict at most every 250 ticks, a fallback order always.
		void TeamWaveRecord(int now, string verdict, string detail)
		{
			if (DiagnosticWriter == null || (verdict == "idle" && now - teamWaveLogTick < 250))
				return;

			teamWaveLogTick = now;
			DiagnosticTeamEvent("team_wave_" + verdict, "tick=" + now + " " + detail + " leader=" + teamLeadKey);
		}
	}
}
