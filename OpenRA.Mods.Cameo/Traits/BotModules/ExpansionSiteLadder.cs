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

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// EXP-FOLLOWUP-01 (d1) (M7 site ladder, row exp_site_ladder; design 01 + addendum 02, Fable F3/F4/F8/F9). The pure part of the per-yard site ladder: the
	/// counts one expansion yard's site holds, the rung DERIVED from them (F3: the rung is a log label, never stored as a state that has to be advanced), the
	/// changed-only row rule, and the loss cause of a yard record. No world access; the planner fills the counts in its replan census.
	/// </summary>
	internal static class ExpansionSiteLadder
	{
		/// <summary>P1 refinery, P2 defences, P3 production, P4 depot and radar, then Done. Strict order.</summary>
		internal enum Rung { P1, P2, P3, P4, Done }

		/// <summary>The production kinds of the base builder's lists. One building may be several kinds (a hatchery is a barracks and a factory).</summary>
		[Flags]
		internal enum ProductionKind
		{
			None = 0,
			Barracks = 1,
			Vehicles = 2,
			Other = 4, // in ProductionTypes and in none of the three other lists (mostly air)
			Naval = 8,
		}

		/// <summary>
		/// d1 named prior: the P2 floor is the R1 floor (600, the value FrontCoverMinValue already uses). d2 swaps in the full R1 target
		/// (max(600, 0.25 x site value, 1.5 x observed enemy strength)) behind the SiteDefenceBudget seam.
		/// </summary>
		internal const int DefenceFloorValue = 600;

		/// <summary>The site radius when no base builder is there to read ExpansionSafetyScanCells from (its code default).</summary>
		internal const int DefaultSiteRadiusCells = 12;

		internal const string CauseKilled = "killed";
		internal const string CauseRemoved = "removed";
		internal const string CauseCaptured = "captured";
		internal const string CauseGone = "gone";
		internal const string RungNone = "none";

		/// <summary>
		/// The counts of one site. ProductionRequired = the kinds the ladder asks for at this site; ProductionMissing = required and not at the site.
		/// </summary>
		internal readonly record struct Counts(bool Refinery, int DefenceValue, int Defences, ProductionKind ProductionHave, ProductionKind ProductionRequired,
			bool Depot, bool Radar)
		{
			public ProductionKind ProductionMissing => ProductionRequired & ~ProductionHave;
		}

		/// <summary>The census accumulator of one site (a mutable struct, filled in place in an array).</summary>
		internal struct Tally
		{
			public bool Refinery;
			public int DefenceValue;
			public int Defences;
			public ProductionKind Production;
			public bool Depot;
			public bool Radar;

			public readonly Counts ToCounts(ProductionKind required) => new(Refinery, DefenceValue, Defences, Production, required, Depot, Radar);
		}

		/// <summary>F3: the rung is derived from the counts every evaluation. P1 no refinery; P2 defence value below the floor; P3 a required production kind
		/// missing; P4 the depot or the radar missing; else Done.</summary>
		internal static Rung Derive(in Counts c, int defenceFloor = DefenceFloorValue)
		{
			if (!c.Refinery)
				return Rung.P1;

			if (c.DefenceValue < defenceFloor)
				return Rung.P2;

			if (c.ProductionMissing != ProductionKind.None)
				return Rung.P3;

			if (!c.Depot || !c.Radar)
				return Rung.P4;

			return Rung.Done;
		}

		internal static string Label(Rung rung) => rung switch
		{
			Rung.P1 => "P1",
			Rung.P2 => "P2",
			Rung.P3 => "P3",
			Rung.P4 => "P4",
			_ => "Done",
		};

		/// <summary>
		/// The changed-only rule of exp_site_state: a row when nothing was logged for the yard yet, the rung label changed, or any count changed. The same
		/// counts and the same rung on the next replan write nothing.
		/// </summary>
		internal static bool RowDue(string lastLabel, in Counts last, Rung rung, in Counts now) =>
			lastLabel == null || lastLabel != Label(rung) || last != now;

		/// <summary>The production kinds of one building type from the base builder's lists (null lists are empty).</summary>
		internal static ProductionKind Kind(string name, IReadOnlySet<string> barracks, IReadOnlySet<string> vehicles, IReadOnlySet<string> production,
			IReadOnlySet<string> naval)
		{
			if (name == null)
				return ProductionKind.None;

			var kind = ProductionKind.None;
			if (barracks != null && barracks.Contains(name))
				kind |= ProductionKind.Barracks;

			if (vehicles != null && vehicles.Contains(name))
				kind |= ProductionKind.Vehicles;

			if (naval != null && naval.Contains(name))
				kind |= ProductionKind.Naval;

			if (kind == ProductionKind.None && production != null && production.Contains(name))
				kind = ProductionKind.Other;

			return kind;
		}

		/// <summary>
		/// d1: the kinds a site needs = the kinds the player owns anywhere (proof the faction can build them), naval left out (R2: naval only where water
		/// placement is legal at the site; that test arrives with d3).
		/// </summary>
		internal static ProductionKind Required(ProductionKind ownedAnywhere) => ownedAnywhere & ~ProductionKind.Naval;

		/// <summary>"barracks+vehicles" style text for a row; "none" for no kind.</summary>
		internal static string Kinds(ProductionKind kinds)
		{
			if (kinds == ProductionKind.None)
				return "none";

			var text = string.Empty;
			if ((kinds & ProductionKind.Barracks) != 0)
				text = "barracks";

			if ((kinds & ProductionKind.Vehicles) != 0)
				text = text.Length == 0 ? "vehicles" : text + "+vehicles";

			if ((kinds & ProductionKind.Other) != 0)
				text = text.Length == 0 ? "other" : text + "+other";

			if ((kinds & ProductionKind.Naval) != 0)
				text = text.Length == 0 ? "naval" : text + "+naval";

			return text;
		}

		/// <summary>
		/// The index of the nearest site centre within <paramref name="radius"/> cells (inclusive, squared Euclidean), else -1. A tie goes to the lower index
		/// (the records are in yard id order), so a building between two sites counts at exactly one.
		/// </summary>
		internal static int NearestWithin(CPos cell, IReadOnlyList<CPos> centres, int radius)
		{
			if (centres == null || radius < 0)
				return -1;

			var limit = (long)radius * radius;
			var best = -1;
			var bestDistance = long.MaxValue;
			for (var i = 0; i < centres.Count; i++)
			{
				var d = (long)(cell - centres[i]).LengthSquared;
				if (d <= limit && d < bestDistance)
				{
					best = i;
					bestDistance = d;
				}
			}

			return best;
		}

		/// <summary>
		/// F4: why a yard record ended. Killed (dead), removed (disposed alive: sold, or a transform that was not matched as a pack-up), captured (its owner
		/// changed: the engine removes the actor, sets the new owner, then adds it again), gone (the actor is no longer there to tell). A pack-up is NOT a
		/// loss and never reaches this: it is told apart when the MCV is added (see the planner's SiteLadderNotePacked).
		/// </summary>
		internal static string LossCause(bool found, bool dead, bool willDispose, bool ownerChanged)
		{
			if (!found)
				return CauseGone;

			if (dead)
				return CauseKilled;

			if (willDispose)
				return CauseRemoved;

			return ownerChanged ? CauseCaptured : CauseGone;
		}
	}
}
