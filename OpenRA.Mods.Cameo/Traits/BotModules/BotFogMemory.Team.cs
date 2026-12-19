#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// BOT-WORLD-MODEL-01 step 5 slice 1 (row bwm_team_memory): the seam between this per-bot fog memory and the team's one memory (<see cref="TeamMemoryBoard"/>).
	/// Armed (the module's switch, a joined board, the ablation row on), <see cref="Observe"/> does not walk anything for an enemy the board covers: the team writer already recorded
	/// what every living member sees, and <see cref="Remembered"/> / <see cref="KnownDetectors"/> read the team table, so every reader of this class (the Situation door and the
	/// modules behind it) switches together. When the board declines a tick, or does not cover an enemy (an owner some living member is not at war with), the old per-bot
	/// path runs unchanged for that Rebuild: <see cref="teamServing"/> is decided again at every Observe and the door follows it.
	/// The two Record methods are the writer's: the one place a record is built from a sighting for the team table, with the same classification, cloak and style hooks as Observe.
	/// </summary>
	internal sealed partial class BotFogMemory
	{
		TeamMemoryBoard.Member team;
		bool teamServing;
		AblationLatch ablateTeamMemory;
		AblationLatch ablateTeamRegions;

		internal void AttachTeam(TeamMemoryBoard.Member member)
		{
			team = member;
		}

		/// <summary>The switch is on (a joined board) and the DEV ablation row bwm_team_memory is not switched off for this bot.</summary>
		internal bool TeamMemoryOn => team != null && info.TeamMemory01 && !ablateTeamMemory.Off(viewer, AblationIds.TeamMemory);

		/// <summary>True when the last Observe of this bot was served by the team board (the door reads the team table for the enemies the board covers).</summary>
		internal bool TeamServing => teamServing && TeamMemoryOn;

		internal int ObservationTimeoutTicks => info.ObservationTimeoutTicks;

		internal bool SkipFrozen => info.SkipHiddenShroudedFrozen && !ablateFrozenSkip.Off(viewer, AblationIds.FogFrozenSkip);

		// Observe, team side: true = the board observed this enemy for the viewer (the old walk is skipped) and the count is the enemy harvesters this bot views right now.
		// The pass runs at the first call of a tick for any member of the team; the DEV verify keeps the old walk running next to it (nothing it computes is used).
		// F2-b: one table owns an enemy at a time. While the board serves it the team table owns it; when the old walk is about to run for an enemy the board served last (a declined tick,
		// or the enemy left the cover set) the team's records REPLACE the own table once and the own walk owns it from then on. An enemy the own walk always maintained is never touched.
		bool ObserveByTeam(OpenRA.Player enemy, out int visibleHarvesters)
		{
			visibleHarvesters = 0;
			teamServing = team.Serve();
			var served = teamServing && team.Covers(enemy);
#if CAMEO_DEV_LOGGING
			if (info.VerifyTeamMemory)
				return false;
#endif
			if (served)
			{
				handOver.MarkTeamServed(enemy);
				visibleHarvesters = team.VisibleHarvesters(enemy);
				return true;
			}

			if (handOver.TakeOverByOwnWalk(enemy))
			{
				ReplaceTable(Table(enemy), team.RememberedRaw(enemy));
				ownTableVersion++;
			}

			return false;
		}

		readonly TeamHandOver<OpenRA.Player> handOver = new();

		// SnapshotFrozen, team side: the per-bot frozen snapshot is not built while the board serves every enemy of this Rebuild (the board reads each member's layer once per pass).
		bool TeamServes(ICollection<OpenRA.Player> enemies)
		{
			if (!TeamMemoryOn || enemies == null)
				return false;

#if CAMEO_DEV_LOGGING
			if (info.VerifyTeamMemory)
				return false;
#endif
			if (!team.Serve())
				return false;

			foreach (var enemy in enemies)
				if (!team.Covers(enemy))
					return false;

			return true;
		}

		/// <summary>F2-b (pure): the bot's own table for an enemy becomes the team's records (clear, then copy; the records are never mutated after they are built, so the references are shared).</summary>
		internal static int ReplaceTable(Dictionary<uint, ObservedActor> table, IEnumerable<ObservedActor> teamRecords)
		{
			table.Clear();
			foreach (var record in teamRecords)
				table[record.ActorID] = record;

			return table.Count;
		}

		/// <summary>BWM step 5 slice 2 (row bwm_team_regions): the team's roll-up of this enemy in <paramref name="space"/>'s index space, or null (switch off, ablated, the board did not serve this enemy this tick): the caller then rolls up its own table. The array is shared; never mutate its regions.</summary>
		internal RegionMemory.Region[] TeamRegions(OpenRA.Player enemy, RegionMemory space, int tick)
		{
			if (!info.TeamRegions01 || ablateTeamRegions.Off(viewer, AblationIds.TeamRegions) || !TeamReads(enemy))
				return null;

			return team.RegionsFor(enemy, space, tick);
		}

		// BWM step 5 slice 5 (row bwm_harvester_counts): the resource-map indice enemy counts from remembered records. One view per bot. The RECORD pass (every remembered record of every enemy, placed in the
		// indices) is keyed on what can change its result: the resource-map grid, which table answered (the team's Generation, the bot's own-table version, whether the board serves) and nothing else; the
		// tables change once per Observe, not per tick. The friendly counts are read from the engine indices on each asked tick (one array write per indice). The record source is the door (Remembered): the team
		// table for the enemies the board serves, else the bot's own table, so a declined tick never flips the harvester back to the live engine counts.
		AblationLatch ablateHarvesterCounts;
		IndiceEnemyView harvesterView;
		ResourceMapBotModule harvesterViewMap;
		int harvesterViewTick = -1;
		int harvesterViewTeamGeneration = -1;
		int harvesterViewOwnVersion = -1;
		bool harvesterViewTeam;
		int ownTableVersion;

		/// <summary>Raised whenever the bot's own table is written (the own walk of Observe, the hand-over replace): part of the key of the harvester view.</summary>
		internal void OwnTableChanged() => ownTableVersion++;

		internal bool HarvesterCountsOn => info.HarvesterTeamCounts01 && !ablateHarvesterCounts.Off(viewer, AblationIds.HarvesterCounts);

		/// <summary>The remembered enemy counts per indice of <paramref name="map"/> for this world tick, or null (row off or ablated, no map). The view is shared: never mutate it.</summary>
		internal IndiceEnemyView HarvesterView(ResourceMapBotModule map, int tick)
		{
			if (!HarvesterCountsOn || map == null)
				return null;

			var length = map.GetIndicesLength();
			if (length <= 0)
				return null;

			var serving = TeamServing;
			var teamGeneration = team?.Generation ?? 0;
			var sameGrid = harvesterView != null && harvesterViewMap == map && harvesterView.Length == length;
			if (sameGrid && harvesterViewTick == tick)
				return harvesterView;

			var recordsCurrent = sameGrid && harvesterViewTeam == serving && harvesterViewTeamGeneration == teamGeneration && harvesterViewOwnVersion == ownTableVersion;
			if (!recordsCurrent)
			{
#if CAMEO_DEV_LOGGING
				var buildTimer = System.Diagnostics.Stopwatch.StartNew();
				var recordCount = 0;
#endif
				if (!sameGrid)
				{
					var centres = new CPos[length];
					for (var i = 0; i < length; i++)
						centres[i] = map.GetIndice(i).IndiceCenter;

					harvesterView = new IndiceEnemyView(centres, map.GetIndiceColumnCount(), map.GetIndiceRowCount(), map.GetIndiceScanRadius());
					harvesterViewMap = map;
				}

				harvesterView.Reset();
				var baseTypes = map.Info.EnemyBaseBuildingTypes;
				foreach (var enemy in viewer.World.Players)
				{
					if (enemy == viewer || enemy.NonCombatant || viewer.RelationshipWith(enemy) != PlayerRelationship.Enemy)
						continue;

					foreach (var record in Remembered(enemy))
					{
						harvesterView.Add(record.Location, record.Info != null && baseTypes.Contains(record.Info.Name));
#if CAMEO_DEV_LOGGING
						recordCount++;
#endif
					}
				}

				harvesterViewTeam = serving;
				harvesterViewTeamGeneration = teamGeneration;
				harvesterViewOwnVersion = ownTableVersion;
#if CAMEO_DEV_LOGGING
				harvesterBuilds++;
				harvesterWindowRecords = System.Math.Max(harvesterWindowRecords, recordCount);
				harvesterWindowMaxMs = System.Math.Max(harvesterWindowMaxMs, buildTimer.Elapsed.TotalMilliseconds);
#endif
			}

			// Own and allied actors are always known, so the engine's friendly counts of each indice are an honest read.
			for (var i = 0; i < length; i++)
			{
				var indice = map.GetIndice(i);
				harvesterView.SetFriendly(i, indice.FriendlyBaseCount, indice.FriendlyUnitCount);
			}

			harvesterViewTick = tick;
#if CAMEO_DEV_LOGGING
			LogHarvesterCounts(map, tick);
#endif
			return harvesterView;
		}

#if CAMEO_DEV_LOGGING
		// DEV only. Every DEV build writes the window maximum of the record pass (and the pass count and the largest record count) once per 600 ticks; only the live compare is behind VerifyTeamMemory.
		// A difference in the compare is expected both ways: remembered > live is a record the enemy has left; remembered < live is an enemy nobody on the team has seen. Never used for a decision.
		int harvesterLogTick = -1;
		double harvesterWindowMaxMs;
		int harvesterBuilds;
		int harvesterWindowRecords;

		void LogHarvesterCounts(ResourceMapBotModule map, int tick)
		{
			if (harvesterLogTick >= 0 && tick - harvesterLogTick < 600)
				return;

			harvesterLogTick = tick;
			int differing = 0, rememberedMore = 0, liveMore = 0;
			if (info.VerifyTeamMemory)
			{
				for (var i = 0; i < harvesterView.Length; i++)
				{
					harvesterView.Raw(i, out var rememberedBase, out var rememberedUnit);
					var indice = map.GetIndice(i);
					var remembered = rememberedBase + rememberedUnit;
					var live = indice.EnemyBaseCount + indice.EnemyUnitCount;
					if (remembered == live)
						continue;

					differing++;
					if (remembered > live)
						rememberedMore++;
					else
						liveMore++;
				}
			}

			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(viewer.World))
				Log.Write("debug", $"HARV-COUNTS DIFF tick={tick} player={viewer.PlayerName} indices={harvesterView.Length} compare={info.VerifyTeamMemory} differing={differing} remembered_more={rememberedMore} live_more={liveMore} team={harvesterViewTeam} builds={harvesterBuilds} max_records={harvesterWindowRecords} build_ms_window_max={harvesterWindowMaxMs:F3}");
			harvesterWindowMaxMs = 0;
			harvesterBuilds = 0;
			harvesterWindowRecords = 0;
		}
#endif

		bool TeamReads(OpenRA.Player enemy) => teamServing && TeamMemoryOn && team.Covers(enemy);

		void ResolveStyleObserver()
		{
			if (styleObserverResolved)
				return;

			styleObserver = viewer.PlayerActor.TraitOrDefault<ObservedStyleBotModule>();
			styleObserverResolved = true;
		}

		/// <summary>The team writer's record of a live sighting: the classification, cloak and (apparent) style of one enemy actor a member views. ApparentInfo is called once per record.</summary>
		internal ObservedActor RecordLive(Actor actor, OpenRA.Player enemy, int tick)
		{
			ResolveStyleObserver();
			var record = ClassifyObserved(actor.Info, actor.ActorID, actor.Location, actor.GetEnabledTargetTypes(), tick);
			record.Cloaked = actor.Info.HasTraitInfo<CloakInfo>();
			if (styleObserver?.CollectAppearance == true)
			{
				var apparent = styleObserver.ApparentInfo(actor, enemy);
				if (apparent != null)
					record.StyleAppearance = StyleAppearance(apparent, actor.ActorID, actor.Location, tick);
			}

			return record;
		}

		/// <summary>The team writer's record of a frozen actor (always a first sight: the writer skips ids already in the table).</summary>
		internal ObservedActor RecordFrozen(FrozenActor fa, OpenRA.Player enemy, int tick)
		{
			ResolveStyleObserver();
			var record = ClassifyObserved(fa.Info, fa.ID, viewer.World.Map.CellContaining(fa.CenterPosition), fa.TargetTypes, tick);
			record.Cloaked = fa.Info.HasTraitInfo<CloakInfo>();
			if (styleObserver?.CollectAppearance == true && !fa.Hidden && !fa.Shrouded && styleObserver.ApparentInfo(fa, enemy) is ActorInfo apparent)
				record.StyleAppearance = StyleAppearance(apparent, fa.ID, record.Location, tick);

			record.FirstSeenTick = tick;
			return record;
		}

#if CAMEO_DEV_LOGGING
		// DEV verify (row bwm_team_memory, switch VerifyTeamMemory): the old walk ran for this enemy as well; compare its table with the team's. Reads only, never used for a decision.
		void VerifyAgainstTeam(OpenRA.Player enemy)
		{
			if (!info.VerifyTeamMemory || team == null || !teamServing || !team.Covers(enemy))
				return;

			team.CompareWith(enemy, Table(enemy));
		}
#endif
	}

	/// <summary>
	/// F2-b (pure, generic over the enemy key so it is testable without a world): who owns an enemy's table. <see cref="MarkTeamServed"/> = the team table owns it. <see cref="TakeOverByOwnWalk"/> is
	/// called when the old walk is about to run: true exactly once after a team-served stretch (the caller replaces the own table from the team's records and the own walk owns it from now on),
	/// false for an enemy the own walk already owns or that was never team-served.
	/// </summary>
	internal sealed class TeamHandOver<TKey>
	{
		readonly HashSet<TKey> teamOwned = new();

		public void MarkTeamServed(TKey enemy) => teamOwned.Add(enemy);

		public bool TakeOverByOwnWalk(TKey enemy) => teamOwned.Remove(enemy);
	}
}
