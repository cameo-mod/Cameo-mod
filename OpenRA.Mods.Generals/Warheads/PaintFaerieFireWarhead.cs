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
using OpenRA.Mods.Common.Warheads;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Warheads
{
	[Desc("Paints the target with the faerie-fire mark for Duration ticks (ZH FAERIE_FIRE). Deals no damage.")]
	public class PaintFaerieFireWarhead : Warhead
	{
		[Desc("How long the mark lasts, in game ticks.")]
		public readonly int Duration = 5;

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			if (target.Type != TargetType.Actor)
				return;

			var mark = target.Actor.TraitOrDefault<FaerieFireMark>();
			if (mark == null)
				return;

			mark.Paint(target.Actor.World.WorldTick + Duration);
		}
	}
}
