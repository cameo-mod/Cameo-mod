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

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("BOT_ARMY_ESTIMATE E1-d (FOG-PREDICT, PT1218 finding 2): the loss predictor scales the visible foe side to the estimated enemy army (square law). Armed in ai.yaml (six generic blocks); the ablation enemy_estimate_predict is the off-path.")]
		public readonly bool EnemyEstimatePredict = false;
	}
}
