#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Linq;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCA
	{
		// AIR-TACTICAL-JUMP-01 (ranks 375, 376): the learned far-target distance (cells) and the share of the squad's value that must be able to
		// jump. Read through RefineryLearn.Resolve; with no provider, or no learned value yet, the Info prior is used.
		public const string TacticalJumpDistanceKnob = "air.tactical_jump_distance_cells";
		public const string TacticalJumpShareKnob = "air.tactical_jump_share_permille";

		AblationLatch ablateTacticalJump;
		IBotLearnedKnobs tacticalJumpKnobs;
		bool tacticalJumpKnobsResolved;

		// Switch row tactical_jump (capability): the Info flag, armed in ai.yaml, and the ablation. Off = no group jump.
		internal bool TacticalJumpOn => Info.TacticalJumpOn && !ablateTacticalJump.Off(Player, AblationIds.TacticalJump);

		internal int TacticalJumpDistanceCells => ResolveTacticalJumpKnob(TacticalJumpDistanceKnob, Info.TacticalJumpDistanceCells, 4, 60);

		internal int TacticalJumpSharePermille => ResolveTacticalJumpKnob(TacticalJumpShareKnob, Info.TacticalJumpSharePermille, 0, 1000);

		// The engage line of this seat (the same army.engage_line_permille the team blob reads); 0 = inert, so the jump fails closed.
		internal int JumpEngageLinePermille() => TeamLeadEngageLinePermille();

		// The enemy observed at the target: the fog-honest read the team blob uses for the same line.
		internal long JumpObservedEnemyAt(WPos target) => TeamLeadObservedEnemyAt(target);

		// A unit's value in the squad's own read (the same one the air and squad code uses).
		internal int JumpUnitValue(Actor actor) => UnitValue(actor);

		// The merged threat on the landing cell (the same read as the bomber route risk).
		internal int JumpLandingThreatAt(CPos cell) => BomberRouteThreatAt(cell);

		int ResolveTacticalJumpKnob(string key, int prior, int min, int max)
		{
			if (!tacticalJumpKnobsResolved)
			{
				tacticalJumpKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				tacticalJumpKnobsResolved = true;
			}

			return RefineryLearn.Resolve(tacticalJumpKnobs, key, prior, min, max);
		}
	}
}
