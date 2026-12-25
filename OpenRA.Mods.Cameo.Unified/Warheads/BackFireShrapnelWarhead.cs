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
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Warheads
{
	[Desc("The AS warhead of the same name, except that it does nothing when an earlier warhead of the same weapon has already",
		"killed the target. The original asks for the position of that target, and the game closes.")]
	public class BackFireShrapnelWarhead : OpenRA.Mods.AS.Warheads.BackFireShrapnelWarhead
	{
		public override void DoImpact(in Target target, WarheadArgs args)
		{
			if (target.Type != TargetType.Invalid)
				base.DoImpact(target, args);
		}
	}
}
