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
	class StateMachineCA
	{
		IState currentState;
		IState previousState;

		public IState CurrentState => currentState;

		public void Update(SquadCA squad)
		{
			if (currentState != null)
				currentState.Tick(squad);
		}

		public void ChangeState(SquadCA squad, IState newState, bool rememberPrevious)
		{
			// PRESSURE-02 R5 (one authority): a squad a pressure play holds never leaves the hold by a state change; the play's context releases or dismisses it.
			if (currentState is PressureHoldState && newState is not PressureHoldState)
				return;

			if (rememberPrevious)
				previousState = currentState;

			if (currentState != null)
			{
				squad.SquadManager?.TpRecall(squad);
				currentState.Deactivate(squad);
			}

			if (newState != null)
				currentState = newState;

			if (currentState != null)
				currentState.Activate(squad);
		}

		public void RevertToPreviousState(SquadCA squad, bool saveCurrentState)
		{
			ChangeState(squad, previousState, saveCurrentState);
		}
	}

	interface IState
	{
		void Activate(SquadCA bot);
		void Tick(SquadCA bot);
		void Deactivate(SquadCA bot);
	}
}
