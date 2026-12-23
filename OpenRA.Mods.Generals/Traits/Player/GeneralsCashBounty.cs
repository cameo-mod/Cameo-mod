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

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	// Retail Player.cpp doBountyForKill: the killer's player is paid a share of the victim's cost. The amount, the floating text and the
	// enemies-only rule are the engine's GivesBounty/TakesBounty, so a kill pays what the two traits paid; nothing is needed on the victim.
	public static class CashBountyMath
	{
		/// <summary>The best share among the ranks the killer has; 0 with none.</summary>
		public static int Percentage(IEnumerable<KeyValuePair<string, int>> levels, Func<string, bool> has)
		{
			return levels.Where(l => has(l.Key)).Select(l => l.Value).DefaultIfEmpty(0).Max();
		}

		public static int Amount(int cost, int percentage, PlayerRelationship killerToVictim)
		{
			return killerToVictim == PlayerRelationship.Enemy && cost > 0 && percentage > 0 ? cost * percentage / 100 : 0;
		}
	}

	[TraitLocation(SystemActors.Player)]
	[Desc("Retail Generals Cash Bounty. Goes on the Player actor of every player: when one of that player's actors is killed by an enemy whose owner has a",
		"Cash Bounty rank, the killer's owner is paid the rank's share of the victim's cost. The victim needs no trait, so units of every mod faction count.")]
	public class GeneralsCashBountyInfo : TraitInfo
	{
		[FieldLoader.Require]
		[Desc("Prerequisite to percentage of the victim's cost. The highest one the killer's owner has counts.")]
		public readonly FrozenDictionary<string, int> Levels = null;

		[Desc("Show the amount won over the victim.")]
		public readonly bool ShowBounty = true;

		public override object Create(ActorInitializer init) { return new GeneralsCashBounty(this); }
	}

	public class GeneralsCashBounty : INotifyKilled
	{
		readonly GeneralsCashBountyInfo info;

		// what the passengers that died with a transport paid, to show one total over it as GivesBounty does
		readonly Dictionary<Actor, (int Tick, int Amount)> passengers = new();

		public GeneralsCashBounty(GeneralsCashBountyInfo info)
		{
			this.info = info;
		}

		// Health tells the victim owner's player actor about every death: self is the victim
		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			var attacker = e.Attacker;
			if (attacker == null || attacker.Disposed)
				return;

			var killer = attacker.Owner;
			var relationship = killer.RelationshipWith(self.Owner);
			if (relationship != PlayerRelationship.Enemy)
				return;

			var techTree = killer.PlayerActor.TraitOrDefault<TechTree>();
			if (techTree == null)
				return;

			var percentage = CashBountyMath.Percentage(info.Levels, p => techTree.HasPrerequisites(new[] { p }));
			var amount = CashBountyMath.Amount(self.GetSellValue(), percentage, relationship);

			var shown = amount;
			if (passengers.Remove(self, out var carried) && carried.Tick == self.World.WorldTick)
				shown += carried.Amount;

			if (amount > 0)
				killer.PlayerActor.Trait<PlayerResources>().ChangeCash(amount);

			if (!self.IsInWorld)
			{
				var transport = self.TraitOrDefault<Passenger>()?.Transport;
				if (transport != null && amount > 0)
				{
					var mine = transport.Owner.PlayerActor.Trait<GeneralsCashBounty>().passengers;
					var before = mine.TryGetValue(transport, out var was) && was.Tick == self.World.WorldTick ? was.Amount : 0;
					mine[transport] = (self.World.WorldTick, before + amount);
				}

				return;
			}

			if (info.ShowBounty && shown > 0 && killer.IsAlliedWith(self.World.RenderPlayer))
			{
				var position = self.CenterPosition;
				var color = attacker.OwnerColor();
				self.World.AddFrameEndTask(w => w.Add(new FloatingText(position, color, FloatingText.FormatCashTick(shown), 30)));
			}
		}
	}
}
