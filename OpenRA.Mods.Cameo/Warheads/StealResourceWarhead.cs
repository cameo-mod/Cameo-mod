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

using System;
using OpenRA.GameRules;
using OpenRA.Mods.AS.Warheads;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Warheads
{
	[Desc("Steals cash from the target actor's owner.")]
	public class StealResourceWarhead : WarheadAS
	{
		[Desc("Amount of resources to steal from the affected player.")]
		public readonly int Cash = 10;

		[Desc("Whether to show the cash tick indicators rising from the actor.")]
		public readonly bool ShowTicks = true;

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			// CP95-R1: WeaponInfo.Impact dispatches DoImpact without the Warhead validity checks, so the
			// relationship and target-type rules are enforced here. Enemy only: never from an ally, a
			// neutral or the thief's own account.
			var firedBy = args.SourceActor;
			var victim = target.Actor;
			if (firedBy == null || victim == null || victim.IsDead || !victim.IsInWorld)
				return;

			if (firedBy.Owner == victim.Owner ||
				firedBy.Owner.RelationshipWith(victim.Owner) != PlayerRelationship.Enemy ||
				!IsValidAgainst(victim, firedBy))
				return;

			var targetResources = victim.Owner.PlayerActor.Trait<PlayerResources>();
			var selfResources = firedBy.Owner.PlayerActor.Trait<PlayerResources>();

			// The sum is taken in long so this line cannot wrap. Near Int32.MaxValue the debit below is still refused:
			// PlayerResources.TakeCash compares against the int GetCashAndResources(), which wraps, so the thief gets nothing.
			var available = Math.Max(0L, (long)targetResources.Cash + targetResources.Resources);
			var stolen = (int)Math.Min(Math.Max(0, Cash), available);

			// Credit the thief only for an actual debit (TakeCash refuses when the funds fall short).
			if (stolen == 0 || !targetResources.TakeCash(stolen))
				return;

			selfResources.GiveCash(stolen);

			if (ShowTicks)
			{
				var position = victim.CenterPosition;
				var color = firedBy.Owner.Color;
				firedBy.World.AddFrameEndTask(w => w.Add(new FloatingText(position, color, FloatingText.FormatCashTick(stolen), 30)));
			}
		}
	}
}
