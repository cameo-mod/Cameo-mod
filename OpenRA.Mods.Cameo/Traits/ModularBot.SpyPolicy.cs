#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion


namespace OpenRA.Mods.Cameo.Traits
{
	public sealed partial class ModularBot
	{
		// Check queued work too, including a member of an order from another lane.
		internal bool HasOtherSpyWork(Actor mover, bool includeSpy = false)
		{
			foreach (var entry in orders)
			{
				var order = entry.Order;
				if (order.Subject == mover && (includeSpy || !BotModules.EngineerBotModule.TaggedSpyOrder(order)))
					return true;

				if (order.GroupedActors != null)
					foreach (var member in order.GroupedActors)
						if (member == mover)
							return true;
			}

			return false;
		}
	}
}
