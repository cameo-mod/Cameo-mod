#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// ARMY-BLOB-01 F1c (pure, row tl_blob_all). Fable FIX F1 (R_ARMY_BLOB_01_F1C_B250F7D7_01): a guerrilla squad is born in the idle state, so "idle" alone took
	/// every new raid into the blob before its first pick. A raider joins only after it showed it has no job (idle with no target for a window: its own pick
	/// failed, or it came back from a raid and found nothing), and only within the learned raid/blob share (USER 12-09: learned middle ground).
	/// </summary>
	public static class TeamLeadRaider
	{
		/// <summary>The no-job clock: starts the first pass the squad is idle with no target, and is cleared (-1) the moment it has a job again.</summary>
		public static int NoJobSince(int since, bool idleNoTarget, int now) => !idleNoTarget ? -1 : since < 0 ? now : since;

		/// <summary>The squad has been without a job for at least <paramref name="idleTicks"/>.</summary>
		public static bool HasNoJob(int since, int now, int idleTicks) => since >= 0 && now - since >= Math.Max(0, idleTicks);

		/// <summary>
		/// The raid/blob split: the raider units already gathering for the order plus this squad stay within <paramref name="blobPercent"/> of all the seat's
		/// raider units. 0 = no raider joins; 100 = every raider with no job may.
		/// </summary>
		public static bool ShareAllows(int joinedUnits, int squadUnits, int raiderUnits, int blobPercent) =>
			squadUnits > 0 && (long)(joinedUnits + squadUnits) * 100 <= (long)Math.Max(0, raiderUnits) * Math.Clamp(blobPercent, 0, 100);
	}

	/// <summary>
	/// F1c: the learnable numbers of the raid/blob split of a seat. The module builds it from the learned values (IBotLearnedKnobs through RefineryLearn.Resolve,
	/// registry keys below, tools/ai/learnables.yaml ranks 97-98; the yaml prior when no provider). DEV overrides by the same keys sit on top.
	/// </summary>
	public sealed class TeamLeadRaiderTable
	{
		public const string BlobPercentKey = "tl.raider_blob_pct";
		public const string IdleKey = "tl.raider_idle_ticks";
		public const int MaxIdleTicks = 3000;

		/// <summary>
		/// Fable FIX (F1c fix 2, review be12fdb4): the safety floor of the idle window. At 0 a new squad with no target before its first update would be taken on its
		/// first prepare pass (the original F1). The learner, the registry and DEV overrides can never go below it.
		/// </summary>
		public const int MinIdleTicks = 75;

		readonly int blobPercent;
		readonly int idleTicks;
		readonly Dictionary<string, int> overrides = new(StringComparer.Ordinal);

		public TeamLeadRaiderTable(int blobPercent, int idleTicks)
		{
			this.blobPercent = blobPercent;
			this.idleTicks = idleTicks;
		}

		public IReadOnlyDictionary<string, int> Overrides => overrides;

		public void Override(string key, int value) => overrides[key] = value;

		public void ClearOverrides() => overrides.Clear();

		/// <summary>The share of the seat's raider units that may gather with the blob, 0 to 100.</summary>
		public int BlobPct => Math.Clamp(overrides.TryGetValue(BlobPercentKey, out var v) ? v : blobPercent, 0, 100);

		/// <summary>How long a raider sits idle with no target before it counts as having no job, MinIdleTicks to MaxIdleTicks.</summary>
		public int IdleTicks => Math.Clamp(overrides.TryGetValue(IdleKey, out var v) ? v : idleTicks, MinIdleTicks, MaxIdleTicks);
	}
}
