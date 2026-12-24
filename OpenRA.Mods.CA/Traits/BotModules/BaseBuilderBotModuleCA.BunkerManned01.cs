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

using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	public partial class BaseBuilderBotModuleCA
	{
		IBotBunkerCrewProvider bunkerCrewProvider;
		bool bunkerCrewProviderRead;

		System.Collections.Generic.IReadOnlySet<string> fragileWithoutBunkers;

		public bool ManagedBunkerType(string actorName) => BunkerCrewProvider?.OwnsBunkers == true
			&& world.Map.Rules.Actors.TryGetValue(actorName, out var actor) && BotBunkerRule.CrewSite(world.Map.Rules, actor);

		System.Collections.Generic.IReadOnlySet<string> FragileWithoutBunkers() => fragileWithoutBunkers ??=
			fragileNames.Where(name => !world.Map.Rules.Actors.TryGetValue(name, out var actor) || BotBunkerRule.PlannerFragile(world.Map.Rules, actor, true))
				.ToHashSet(System.StringComparer.Ordinal);

		IBotBunkerCrewProvider BunkerCrewProvider
		{
			get
			{
				if (!bunkerCrewProviderRead)
				{
					bunkerCrewProviderRead = true;
					bunkerCrewProvider = player.PlayerActor.TraitsImplementing<IBotBunkerCrewProvider>().FirstOrDefault();
				}

				return bunkerCrewProvider;
			}
		}
	}
}
