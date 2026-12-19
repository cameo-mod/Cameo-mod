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

using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	[TraitLocation(SystemActors.Player)]
	[Desc("Optional per-player fog and exact chance policy for external bot orders.")]
	public class BotOrderFogPolicyInfo : ConditionalTraitInfo
	{
		[Desc("Enable fog-honest targeting and exact percentage chances.")]
		public readonly bool Enabled = false;

		public override object Create(ActorInitializer init) { return new BotOrderFogPolicy(init.Self, this); }
	}

	public class BotOrderFogPolicy : ConditionalTrait<BotOrderFogPolicyInfo>, IBotOrderFogPolicy
#if CAMEO_DEV_LOGGING
		, IBotOrderFogReceipt
#endif
	{
		AblationLatch ablate;
#if CAMEO_DEV_LOGGING
		readonly OpenRA.Player player;
		int lastCandidateFogTick = -1;
#endif

		public BotOrderFogPolicy(Actor self, BotOrderFogPolicyInfo info)
			: base(info)
		{
#if CAMEO_DEV_LOGGING
			player = self.Owner;
#endif
		}

		public bool ExactFor(OpenRA.Player player) => Info.Enabled && !IsTraitDisabled && !ablate.Off(player, AblationIds.BotOrderFogExact);

#if CAMEO_DEV_LOGGING
		public void TargetRefused(string reason)
		{
			if (reason == "candidate_fogged")
			{
				if (lastCandidateFogTick == player.World.WorldTick)
					return;

				lastCandidateFogTick = player.World.WorldTick;
			}

			var sink = player.World.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink?.Enabled != true)
				return;

			sink.Commit(BotDecisionLine.Begin("decision", player.World.WorldTick, "bot_order_fog")
				.Int("seat", System.Array.IndexOf(player.World.Players, player))
				.Str("decision", "refuse")
				.Str("reason", reason));
		}
#endif
	}
}
