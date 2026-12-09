#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// PRESSURE-02 D0b: the state of a squad whose units a pressure play has claimed. It issues nothing and decides nothing: the play moves its units
	/// through the director's context, and the ordinary idle states must not launch them meanwhile. The squad leaves it only through the context's Release
	/// (or a dismissal), never by itself.
	/// </summary>
	class PressureHoldState : GroundStateBaseCA, IState
	{
		public void Activate(SquadCA owner) { }

		public void Tick(SquadCA owner) { }

		public void Deactivate(SquadCA owner) { }
	}
}
