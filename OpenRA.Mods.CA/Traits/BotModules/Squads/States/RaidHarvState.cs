#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// RAID-HARV-01 P2b: the state of a squad that is on a harvester raid. It holds the raid's run record and delegates every tick to the squad manager's raid step (the logic and its fog rules live in SquadManagerBotModuleCA.RaidHarvRun.cs).
	/// The squad enters it from an idle state through the raid's pick and leaves it only through the raid's release (sequence bump, non-queued Stop, then the normal idle state).
	/// </summary>
	class RaidHarvState : GroundStateBaseCA, IState
	{
		internal readonly RaidRun Run;

		public RaidHarvState(RaidRun run)
		{
			Run = run;
		}

		public void Activate(SquadCA owner) { }

		public void Tick(SquadCA owner)
		{
			if (!owner.IsValid)
				return;

			// TARGET-PRIO S1b (rows tp_focus_guerrilla / tp_focus_harass): in the strike the raid's members get the focus plan inside the raid order
			// (harvesters first, no combat-first filter) around the seen raid target; the planned members are left out of the strike attack-move.
			var manager = owner.SquadManager;
			manager.RaidTick(owner, Run, () => HomeLocation(owner), manager.TargetPrioRaidStrikeApplies(owner)
				? actor => TargetPrioIssue(owner, actor.CenterPosition, WDist.FromCells(manager.Info.AttackScanRadius), null, TargetPrioPurposes.Of(owner.Type), null,
					"AttackMove", Target.FromActor(actor))
				: null);
		}

		// Left by anything other than the raid's own release (a dismissal, another module's order): the run ends and issues nothing more.
		public void Deactivate(SquadCA owner) => Run.Intent.Release(null, null);
	}
}
