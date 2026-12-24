#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCA : IBotYardEscortStatus
	{
		bool IBotYardEscortStatus.YardEscortAccepted(BotProtectionRequest request) =>
			!IsTraitDisabled && request.ExpiresTick >= World.WorldTick
			&& yardEscortReceipt is { } held && held.Episode == request.Episode
			&& TryGetProtectionRally(out var rally) && rally == request.Location
			&& GetSquadOfType(SquadCAType.Protection) is { } guard
			&& guard.Units.Any(u => u.Actor is { IsInWorld: true, IsDead: false } actor && actor.Owner == Player);
	}
}
