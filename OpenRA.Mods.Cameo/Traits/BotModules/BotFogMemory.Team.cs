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
		bool ObserveByTeam(OpenRA.Player enemy, out int visibleHarvesters)
		{
			visibleHarvesters = 0;
			teamServing = team.Serve();
			if (!teamServing)
			{
				// F2: a declined tick runs the old walk, but the board served this bot's Rebuilds so far and its own table was never written. Seed it from the team table first,
				// so the walk starts from what the bot remembered and not from an empty (or very old) table. Verify mode keeps the own table as the comparison base.
#if CAMEO_DEV_LOGGING
				if (!info.VerifyTeamMemory)
#endif
					SeedTable(Table(enemy), team.Remembered(enemy));
				return false;
			}

			if (!team.Covers(enemy))
				return false;

#if CAMEO_DEV_LOGGING
			if (info.VerifyTeamMemory)
				return false;
#endif
			visibleHarvesters = team.VisibleHarvesters(enemy);
			return true;
		}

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

		/// <summary>F2 (pure): puts the team's records into the bot's own table for the ids it does not hold (its own, newer records win). The records are never mutated after they are built, so the references are shared.</summary>
		internal static int SeedTable(Dictionary<uint, ObservedActor> table, IEnumerable<ObservedActor> teamRecords)
		{
			var seeded = 0;
			foreach (var record in teamRecords)
				if (!table.ContainsKey(record.ActorID))
				{
					table[record.ActorID] = record;
					seeded++;
				}

			return seeded;
		}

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
}
