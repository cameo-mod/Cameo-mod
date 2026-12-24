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
using System.Runtime.InteropServices;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// PROTECT-LEASH-01 slice 1 (row protect_leash; design PROTECT_LEASH_01_DESIGN_FRONTRUNNER_02.md, Fable review D1/D2). World side of ProtectLeashCA.
	// The leash is measured from the PROTECTED POINT (the damaged own asset that raised the squad, set by ProtectOwn) and is also capped by the distance to the nearest own base
	// building (the home cluster: production, construction yards, refineries). One distance per member would be enough; only the leader and the target are measured each tick.
	// Cost: a flat distance against the anchor, two scans over the cached cluster (a dozen cells), no allocation per tick; the cluster is rebuilt once per ProtectInterval.
	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateProtectLeash;

		readonly List<int> protectHomeXs = new();
		readonly List<int> protectHomeYs = new();
		int protectHomeTick = int.MinValue;
		int protectHomeCore;

		internal bool ProtectLeashOn => Info.ProtectLeashEnabled && !IsTraitDisabled && !ablateProtectLeash.Off(Player, AblationIds.ProtectLeash);

		/// <summary>The leash binds an own-base Protection squad (it has a protected point) that is not serving an ally: an open ally defence or assist leaves the squad alone.</summary>
		internal bool ProtectLeashApplies(SquadCA squad) => squad.ProtectAnchor.HasValue && allyDefendOpen == null && allyAssistOpen == null && ProtectLeashOn;

		/// <summary>The protected point of an own-base raise: the damaged asset if it is alive in the world, else the attacker, else the initial base centre.</summary>
		internal CPos ProtectAnchorCell(Actor victim, Actor attacker)
		{
			if (victim != null && victim.IsInWorld && !victim.IsDead)
				return victim.Location;

			if (attacker != null && attacker.IsInWorld && !attacker.IsDead)
				return attacker.Location;

			return initialBaseCenter;
		}

		/// <summary>True when the raise came from an own harvester under fire: the protected point is a threatened own field, and it counts as core (Orchestrator). Info stays readable on a dead actor.</summary>
		internal static bool ProtectAnchorIsFieldRaise(Actor victim) => victim != null && victim.Info.HasTraitInfo<HarvesterInfo>();

		void RefreshProtectHome()
		{
			var now = World.WorldTick;
			if (protectHomeTick != int.MinValue && now - protectHomeTick < Math.Max(1, Info.ProtectInterval))
				return;

			protectHomeTick = now;
			protectHomeXs.Clear();
			protectHomeYs.Clear();
			foreach (var a in constructionYardBuildings.Actors)
				AddProtectHome(a);

			foreach (var pair in World.ActorsWithTrait<Production>())
				if (pair.Actor.Owner == Player && pair.Actor.Info.HasTraitInfo<BuildingInfo>())
					AddProtectHome(pair.Actor);

			foreach (var pair in World.ActorsWithTrait<Refinery>())
				if (pair.Actor.Owner == Player)
					AddProtectHome(pair.Actor);

			protectHomeCore = ProtectLeashCA.CoreCells(CollectionsMarshal.AsSpan(protectHomeXs), CollectionsMarshal.AsSpan(protectHomeYs));
		}

		void AddProtectHome(Actor actor)
		{
			if (actor == null || actor.IsDead || !actor.IsInWorld)
				return;

			var cell = actor.Location;
			protectHomeXs.Add(cell.X);
			protectHomeYs.Add(cell.Y);
		}

		/// <summary>The leash in cells now: the learned permille of the home cluster's spread, with the squad's own scan radius as the safety floor (a leash inside what the squad can see would hold it back from attackers shooting at the nearest building).</summary>
		internal int ProtectLeashCellsNow()
		{
			RefreshProtectHome();
			var map = World.Map;
			var core = Math.Max(protectHomeCore, Info.ProtectionScanRadius);
			var milli = TeamLeadRaiderKnob(ProtectLeashCA.LeashKnob, ProtectLeashCA.LeashPrior, ProtectLeashCA.MinLeash, ProtectLeashCA.MaxLeash);
			return ProtectLeashCA.LeashCells(core, milli, Math.Max(map.MapSize.Width, map.MapSize.Height));
		}

		/// <summary>The distance in cells from a cell to the nearest own base building; -1 when no home building is known.</summary>
		int ProtectHomeCells(CPos cell)
		{
			RefreshProtectHome();
			return ProtectLeashCA.NearestCells(cell.X, cell.Y, CollectionsMarshal.AsSpan(protectHomeXs), CollectionsMarshal.AsSpan(protectHomeYs));
		}

		/// <summary>True when the cell is beyond the leash from the squad's protected point, or beyond it from the nearest own base building (the cap).
		/// A threatened own field counts as core: when the protected point is a field, it is a home point too, so the cap is the nearer of the field and the nearest building.
		/// The cell is already within the leash of the field here, so the cap holds and only the anchor leash binds.</summary>
		internal bool ProtectBeyond(SquadCA squad, CPos cell, int leash)
		{
			if (squad.ProtectAnchor is { } anchor)
			{
				if (ProtectLeashCA.BeyondLeash(ProtectLeashCA.DistanceCells(cell.X, cell.Y, anchor.X, anchor.Y), leash))
					return true;

				if (squad.ProtectAnchorIsField)
					return false;
			}

			return ProtectLeashCA.BeyondLeash(ProtectHomeCells(cell), leash);
		}

		/// <summary>The cell a squad beyond its leash walks back to: the own base building nearest to it (the protected point when no home building is known).
		/// When the protected point is a threatened own field (it counts as core), the field is a return point too and the nearer of the two wins.</summary>
		internal CPos ProtectReturnCell(SquadCA squad, CPos from)
		{
			RefreshProtectHome();
			var index = ProtectLeashCA.NearestIndex(from.X, from.Y, CollectionsMarshal.AsSpan(protectHomeXs), CollectionsMarshal.AsSpan(protectHomeYs));
			if (index >= 0)
			{
				var home = new CPos(protectHomeXs[index], protectHomeYs[index]);
				if (squad.ProtectAnchorIsField && squad.ProtectAnchor is { } field
					&& ProtectLeashCA.DistanceCells(from.X, from.Y, field.X, field.Y) < ProtectLeashCA.DistanceCells(from.X, from.Y, home.X, home.Y))
					return field;

				return home;
			}

			return squad.ProtectAnchor ?? initialBaseCenter;
		}

		internal void ProtectDiag(SquadCA squad, string reason)
		{
#if CAMEO_DEV_LOGGING
			if (CaptureEscortDev.Active(Player, World.WorldTick) is { Selection: "selected" } trace
				&& TryGetProtectionRally(out var rally) && rally == trace.Rally)
				trace.WalkBacks++;
#endif
			DiagnosticSquadEvent(squad, "protect_leash", reason);
		}
	}
}
