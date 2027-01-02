#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using OpenRA.GameRules;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Warheads
{
	[Desc("Marks enemy and neutral actors around the impact position with a timed Catalyst fuse.",
		"The fuse, chain propagation and target filtering are managed by the CatalystChain world trait;",
		"the base Warhead ValidTargets/InvalidTargets/ValidRelationships fields are not consulted here.")]
	public class CatalystWarhead : Warhead
	{
		[Desc("Radius around the impact position in which actors are catalyzed.")]
		public readonly WDist Range = WDist.FromCells(1);

		[Desc("Number of ticks between being catalyzed and detonating. Must be at least 1.")]
		public readonly int Fuse = 45;

		[Desc("Optional ticks between being catalyzed and detonating for depth-0 targets hit by this warhead.",
			"Values <= 0 fall back to Fuse; depth>=1 chain hops always use Fuse.")]
		public readonly int InitialFuse = 0;

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			if (args == null)
				return;

			var firedBy = args.SourceActor;
			if (firedBy == null || firedBy.World == null || firedBy.Owner == null)
				return;

			if (target.Type == TargetType.Invalid)
				return;

			var chain = firedBy.World.WorldActor.TraitOrDefault<CatalystChain>();
			if (chain == null)
				return;

			var pos = target.CenterPosition;
			Actor directTarget = null;
			if (args.WeaponTarget.Type == TargetType.Actor)
			{
				var candidate = args.WeaponTarget.Actor;
				if (IsWithinImpactReach(candidate, pos, Range))
					directTarget = candidate;
			}

			var initialFuseTicks = InitialFuse > 0 ? InitialFuse : Fuse;
			var chainFuseTicks = Fuse;
			chain.CatalyzeArea(pos, Range, firedBy, initialFuseTicks, chainFuseTicks, directTarget);
		}

		static bool IsWithinImpactReach(Actor actor, WPos pos, WDist range)
		{
			if (actor == null || actor.IsDead || actor.Disposed || !actor.IsInWorld || actor.OccupiesSpace == null)
				return false;

			foreach (var targetPos in actor.EnabledTargetablePositions)
				if (targetPos is HitShape shape && shape.DistanceFromEdge(actor, pos).Length <= range.Length)
					return true;

			return false;
		}
	}
}
