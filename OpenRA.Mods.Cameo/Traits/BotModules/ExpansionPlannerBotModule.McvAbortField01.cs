#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

// MCV-ABORT-FIELD-01 (row mcv_abort_field_01; USER: the MCV never wanders, one goal and no flip-flop; safety gates need decay or exit).
// Counted in debug.log of games 2 and 3: 10 real en-route aborts (MS-3) on 4 of 4 travelling MCVs, one every 312 ticks while the threat stayed in view,
// 6 of the 10 changed the field, some to the far side of the map (76,26 -> 17,32). Each abort parked its field for ParkTicks (3000) on what one
// guard pass saw. With the row on an abort is remembered per MCV for McvAbortReturnTicks:
// - the aborted field is parked only for that time (once per MCV and field; a park that already ends later is kept), and the park is lifted at the first ask at
//   which the reason is gone: the MCV and the field outside every live enemy zone, and no armed enemy in view near the MCV;
// - until then (and until the time is over) the MCV is offered the aborted field or a field that is no farther than it from the MCV or from the base.
// No field in that set = the existing fallback (McvSafeFallback). After the time everything is as before. It orders nothing and searches no path.
using System;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class ExpansionPlannerBotModule
	{
		/// <summary>The pure rules of MCV-ABORT-FIELD-01, free of world state.</summary>
		public static class McvAbortField
		{
			/// <summary>True while the abort is still remembered: fewer than returnTicks ticks old. 0 or less = never.</summary>
			public static bool Live(int abortTick, int now, int returnTicks) => (long)now - abortTick < Math.Max(0, returnTicks);

			/// <summary>A candidate is near when it is no farther than the aborted field from the MCV, or from the base when there is one.</summary>
			public static bool Near(CPos mcv, CPos? baseCentre, CPos aborted, CPos candidate) =>
				(candidate - mcv).LengthSquared <= (aborted - mcv).LengthSquared
				|| (baseCentre is CPos b && (candidate - b).LengthSquared <= (aborted - b).LengthSquared);

			/// <summary>The reason for the abort is gone: the MCV and the field are outside every live enemy zone (grown by the abort margin) and no armed enemy is in view within threatCells.</summary>
			public static bool Clear(bool mcvInZone, bool fieldInZone, int nearestThreatCells, int threatCells) =>
				!mcvInZone && !fieldInZone && !(nearestThreatCells >= 0 && nearestThreatCells <= threatCells);

			/// <summary>The end of the park after an abort. The first abort of a field by an MCV gets the short park; every later one the normal park.
			/// A park that already ends later is never shortened.</summary>
			public static int ParkEnd(int parkedBefore, int now, int returnTicks, int parkTicks, bool firstForField) =>
				Math.Max(parkedBefore, now + (firstForField ? Math.Max(1, returnTicks) : parkTicks));
		}

		AblationLatch ablateMcvAbortField; // ABLATE-01 hook mcv_abort_field_01 (DEV provider only; release = on): off = ParkTicks and any field, as before

		bool McvAbortFieldOn => Info.McvAbortField && !ablateMcvAbortField.Off(player, AblationIds.McvAbortField01);

#if CAMEO_DEV_LOGGING
		int mcvAbortFieldRows;
#endif

		/// <summary>Called by the guard right after it parked the field of a real abort; parkedBefore = the field's park end before that line (0 = none).
		/// Row on, first abort of this field by this MCV: the park is cut to McvAbortReturnTicks and the abort is remembered. A second abort of the same field by the
		/// same MCV keeps the normal park and remembers nothing, so a field is tried again early at most once per MCV. A park that ended later before stays.</summary>
		void McvAbortFieldNote(McvTrack track, int now, int threatCells, int marginCells, int parkedBefore)
		{
			if (track.Field < 0 || !McvAbortFieldOn)
				return;

			var first = (track.AbortShortUsed ??= new System.Collections.Generic.HashSet<int>()).Add(track.Field);
			parkedUntil[track.Field] = McvAbortField.ParkEnd(parkedBefore, now, Info.McvAbortReturnTicks, Info.ParkTicks, first);
			if (!first)
			{
				track.AbortField = -1;
				return;
			}

			track.AbortField = track.Field;
			track.AbortTick = now;
			track.AbortThreatCells = threatCells;
			track.AbortMarginCells = marginCells;
			track.AbortParkUntil = now + Math.Max(1, Info.McvAbortReturnTicks);
		}

		/// <summary>Called once per site ask. True while this MCV's abort is remembered and its field is still scored: the ask is then held to the near set.
		/// When the reason for the abort is gone (McvAbortField.Clear), the abort's own park is lifted here (a park that something else set or extended stays).</summary>
		bool McvAbortFieldAsk(McvSafeContext safe, Actor mcv, int tick, out int field, out CPos centre)
		{
			field = -1;
			centre = default;
			if (!McvAbortFieldOn || !mcvTracks.TryGetValue(mcv.ActorID, out var track) || track.AbortField < 0)
				return false;

			if (!McvAbortField.Live(track.AbortTick, tick, Info.McvAbortReturnTicks))
			{
				track.AbortField = -1;
				return false;
			}

			var scored = false;
			foreach (var f in LastScores)
				if (f.Index == track.AbortField)
				{
					centre = f.Center;
					scored = true;
					break;
				}

			if (!scored)
			{
				track.AbortField = -1;
				return false;
			}

			field = track.AbortField;
			var clear = McvAbortField.Clear(
				McvSafePolicyCA.InZone(mcv.Location, safe.Zones, tick, track.AbortMarginCells),
				McvSafePolicyCA.InZone(centre, safe.Zones, tick, track.AbortMarginCells),
				McvNearestVisibleThreatCells(mcv, track.AbortThreatCells), track.AbortThreatCells);
			var lifted = clear && parkedUntil.TryGetValue(field, out var until) && until == track.AbortParkUntil && parkedUntil.Remove(field);
#if CAMEO_DEV_LOGGING
			if ((lifted || mcvAbortFieldRows < 200) && OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
			{
				mcvAbortFieldRows++;
				Log.Write("debug", $"MCV-ABORT-FIELD-01 seat={player.InternalName} mcv={mcv.ActorID} at={mcv.Location} field={field} centre={centre} age={tick - track.AbortTick} clear={clear} lifted={lifted} tick={tick}");
			}
#else
			_ = lifted;
#endif
			return true;
		}
	}
}
