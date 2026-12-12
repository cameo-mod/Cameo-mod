#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	// E4-b: the team order's enemy at the target through BotFightQuote.EnemyAt (design 02 section 2.8, addendum 03). Off in code (FightQuoteOne).
	public partial class SquadManagerBotModuleCA
	{
		IBotRememberedDefenceProvider[] defenceProviders;
		IBotMobileStaticValues mobileStatic;
		IBotEnemyStrengthEstimate[] enemyEstimates;

		// The remembered defences of every provider, read once per world tick (N1): the quote is asked once per candidate cell, and each read walks every enemy's table.
		List<BotRememberedDefence> rememberedDefences;
		int rememberedDefencesTick = -1;

		internal bool FightQuoteOneOn => Info.FightQuoteOne && !IsTraitDisabled;

		// The seen split is made by the caller (defence test per actor); this reads the remembered sides and the unlocated pool.
		long FightQuoteAt(WPos target, long seenMobile, long seenStatic)
		{
			var cell = World.Map.CellContaining(target);
			var radius = System.Math.Clamp(Info.TeamLeadEngageScanCells, 2, 30);
			var rememberedMobile = threatProviders == null ? 0 : System.Math.Max(0, threatProviders.MergedArmyThreatAt(cell));
			var rememberedStatic = RememberedDefenceWithin(cell, radius);
			var share = TeamLeadRaiderKnob(BotFightQuote.FightUnlocatedKnob, BotFightQuote.FightUnlocatedPrior, BotFightQuote.MinFightUnlocated, BotFightQuote.MaxFightUnlocated);
			return BotFightQuote.EnemyAt(seenMobile, rememberedMobile, seenStatic, rememberedStatic, UnlocatedAtTarget(target), share);
		}

		// The remembered defence value (fog-honest records) within the radius of the cell; an empty memory is 0, never a claim of no defences.
		long RememberedDefenceWithin(CPos cell, int radius)
		{
			if (defenceProviders == null)
				return 0;

			long total = 0;
			var radiusSquared = radius * radius;
			foreach (var defence in RememberedDefencesThisTick())
			{
				var dx = defence.Cell.X - cell.X;
				var dy = defence.Cell.Y - cell.Y;
				if (dx * dx + dy * dy <= radiusSquared)
					total += System.Math.Max(0, defence.Value);
			}

			return total;
		}

		// N1: one read of every provider's records per world tick; a second candidate cell in the same tick reuses the list.
		List<BotRememberedDefence> RememberedDefencesThisTick()
		{
			if (rememberedDefences != null && rememberedDefencesTick == World.WorldTick)
				return rememberedDefences;

			rememberedDefences = new List<BotRememberedDefence>();
			foreach (var provider in defenceProviders)
				rememberedDefences.AddRange(provider.RememberedDefences());

			rememberedDefencesTick = World.WorldTick;
			return rememberedDefences;
		}

		// The unlocated pool at the target: the largest estimate over the enemy-estimate providers, read at the clamped cell.
		long UnlocatedAtTarget(WPos target)
		{
			if (enemyEstimates == null)
				return 0;

			var cell = World.Map.Clamp(World.Map.CellContaining(target));
			long unlocated = 0;
			foreach (var estimate in enemyEstimates)
				unlocated = System.Math.Max(unlocated, estimate.UnlocatedAt(cell));

			return unlocated;
		}

		// The defence test for a seen actor: the same clause the fog memory classifies a record with (IBotMobileStaticValues.IsSeenDefence). No provider = every seen actor is mobile.
		internal bool SeenIsDefence(Actor actor) => mobileStatic != null && mobileStatic.IsSeenDefence(actor);
	}
}
