#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>What a bot knows about a remembered objective (R16-04, fog-honest rule).</summary>
	public enum TargetKnowledge
	{
		/// <summary>Not in sight and nothing remembered: the bot holds no objective to keep. Identical whether the hidden actor is alive, dead or captured.</summary>
		Unknown,

		/// <summary>Seen standing as an enemy now, or remembered as a valid enemy building the bot has not seen change.</summary>
		KnownPresent,

		/// <summary>Seen gone now (dead, out of the world, not an enemy seat's), or the frozen memory was invalidated or belongs to a non-enemy: the bot saw it change.</summary>
		KnownGone,
	}

	/// <summary>The remembered frozen record of an objective, as the bot's own layer holds it.</summary>
	public enum FrozenKnowledge
	{
		/// <summary>The layer has no record of the actor.</summary>
		None,

		/// <summary>The layer saw the actor vanish or change hands (record invalidated).</summary>
		Invalid,

		/// <summary>A valid record whose remembered owner is an enemy seat.</summary>
		ValidEnemy,

		/// <summary>A valid record whose remembered owner is not an enemy seat.</summary>
		ValidNotEnemy,
	}

	/// <summary>
	/// R16-04: the world-free three-state read of an order target. Live actor state (IsDead, IsInWorld, Owner) is read ONLY when the actor is in the bot's sight now
	/// (<paramref name="seenNow"/>, the caller's CanBeViewedByPlayer); a hidden actor that was destroyed or captured out of sight changes nothing: the remembered
	/// static objective stays until the bot sees it gone.
	/// </summary>
	public static class TargetKnowledgeRules
	{
		/// <param name="seenNow">The actor exists and the bot can view it now. Without this the live flags are never consulted.</param>
		/// <param name="liveGone">Only meaningful when <paramref name="seenNow"/>: dead, out of the world, no owner, or not an enemy seat's.</param>
		public static TargetKnowledge Classify(bool seenNow, bool liveGone, FrozenKnowledge frozen)
		{
			if (seenNow)
				return liveGone ? TargetKnowledge.KnownGone : TargetKnowledge.KnownPresent;

			switch (frozen)
			{
				case FrozenKnowledge.ValidEnemy:
					return TargetKnowledge.KnownPresent;
				case FrozenKnowledge.Invalid:
				case FrozenKnowledge.ValidNotEnemy:
					return TargetKnowledge.KnownGone;
				default:
					return TargetKnowledge.Unknown;
			}
		}

		/// <summary>The order keeps its target only while it is known present; Unknown holds nothing to keep, so it ends the order's hold like the old unresolved-id case.</summary>
		public static bool OrderTargetGone(TargetKnowledge knowledge) => knowledge != TargetKnowledge.KnownPresent;
	}
}
