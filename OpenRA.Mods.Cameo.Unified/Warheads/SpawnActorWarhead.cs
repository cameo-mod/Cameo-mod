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
	[Desc("The AS warhead of the same name, given the position of the target instead of the target itself. The original asks for",
		"that position again at the end of the tick; the target may have been removed by then, and the game closes.")]
	public class SpawnActorWarhead : OpenRA.Mods.AS.Warheads.SpawnActorWarhead
	{
		public override void DoImpact(in Target target, WarheadArgs args)
		{
			if (target.IsValidFor(args.SourceActor))
				base.DoImpact(Target.FromPos(target.CenterPosition), args);
		}
	}
}
