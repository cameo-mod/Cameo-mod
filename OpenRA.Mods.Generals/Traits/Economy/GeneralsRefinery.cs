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
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	/// <summary>
	/// Income at retail value (EA SupplyCenterDockUpdate.cpp 100 to 107, GameData ValuePerSupplyBox 75): the arithmetic of what a delivered load pays.
	/// A Generals supply dock pays a fixed credit value for every carried unit whatever resource the map holds, times the product of the dock's IResourceValueModifier percentages.
	/// A fraction of a credit is carried to the next delivery, so a trip of several bales adds up to the exact retail value (a 2 unit worker load of 37.5 a unit is 75).
	/// </summary>
	public static class GeneralsSupplyValue
	{
		/// <summary>Hundredths of a credit paid for one carried unit: the dock's fixed value when it has one, otherwise the map resource's own value (the stock Refinery rule).</summary>
		public static int UnitHundredths(int dockValuePerUnitHundredths, int resourceValue)
		{
			return dockValuePerUnitHundredths > 0 ? dockValuePerUnitHundredths : resourceValue * 100;
		}

		/// <summary>The whole credits paid for count units, and the fraction of a credit left over (0 to under 1) to be carried into the next delivery.</summary>
		public static int Pay(int count, int unitHundredths, IEnumerable<int> percentModifiers, decimal carry, out decimal newCarry)
		{
			var v = count * (decimal)unitHundredths / 100m;
			if (percentModifiers != null)
				foreach (var p in percentModifiers)
					v *= p / 100m;

			v += carry;
			var whole = (int)Math.Floor(v);
			newCarry = v - whole;
			return whole;
		}

		/// <summary>The engine Refinery's storage rule: reduce the count until the paid value fits the free capacity (nothing is reduced when excess is discarded).</summary>
		public static int FitCount(int count, int unitHundredths, IEnumerable<int> percentModifiers, decimal carry, int storageLimit)
		{
			var n = count;
			while (n > 0 && Pay(n, unitHundredths, percentModifiers, carry, out _) > storageLimit)
				n--;
			return n;
		}
	}

	[Desc("A Refinery that pays a fixed value for every carried unit whatever resource the map holds (the Generals supply docks).",
		"With ValuePerUnitHundredths 0 it behaves as the stock Refinery. The other fields are the stock Refinery's. Replaces the Refinery trait of the dock (-Refinery: then this).")]
	public class GeneralsRefineryInfo : RefineryInfo
	{
		[Desc("Hundredths of a credit for one carried unit, whatever the resource (5000 = 50 a unit; 3750 = 37.5). 0 = the map resource's own value.")]
		public readonly int ValuePerUnitHundredths = 0;

		public override object Create(ActorInitializer init) { return new GeneralsRefinery(init.Self, this); }
	}

	public class GeneralsRefinery : Refinery, IAcceptResources, INotifyCreated, ITick, INotifyOwnerChanged
	{
		readonly GeneralsRefineryInfo ginfo;
		PlayerResources playerResources;
		IResourceValueModifier[] modifiers = Array.Empty<IResourceValueModifier>();
		IRefineryResourceDelivered[] delivered = Array.Empty<IRefineryResourceDelivered>();
		decimal carry;
		int displayTick;
		int displayValue;

		public GeneralsRefinery(Actor self, GeneralsRefineryInfo info)
			: base(self, info)
		{
			ginfo = info;
			playerResources = self.Owner.PlayerActor.Trait<PlayerResources>();
			displayTick = info.TickRate;
		}

		void INotifyCreated.Created(Actor self)
		{
			modifiers = self.TraitsImplementing<IResourceValueModifier>().ToArray();
			delivered = self.TraitsImplementing<IRefineryResourceDelivered>().ToArray();
		}

		IEnumerable<int> Percents() { return modifiers.Select(m => m.GetResourceValueModifier()); }

		int IAcceptResources.AcceptResources(Actor self, string resourceType, int count)
		{
			if (!playerResources.Info.ResourceValues.TryGetValue(resourceType, out var resourceValue))
				return 0;

			var unit = GeneralsSupplyValue.UnitHundredths(ginfo.ValuePerUnitHundredths, resourceValue);
			var percents = Percents().ToArray();
			int value;
			if (ginfo.UseStorage)
			{
				var storageLimit = Math.Max(playerResources.ResourceCapacity - playerResources.Resources, 0);
				if (!ginfo.DiscardExcessResources)
					count = GeneralsSupplyValue.FitCount(count, unit, percents, carry, storageLimit);

				value = GeneralsSupplyValue.Pay(count, unit, percents, carry, out carry);
				if (ginfo.DiscardExcessResources)
					value = Math.Min(value, playerResources.ResourceCapacity - playerResources.Resources);

				playerResources.GiveResources(value);
			}
			else
			{
				value = GeneralsSupplyValue.Pay(count, unit, percents, carry, out carry);
				value = playerResources.ChangeCash(value);
			}

			foreach (var notify in self.World.ActorsWithTrait<INotifyResourceAccepted>())
			{
				if (notify.Actor.Owner != self.Owner)
					continue;

				notify.Trait.OnResourceAccepted(notify.Actor, self, resourceType, count, value);
			}

			foreach (var rrd in delivered)
				rrd.ResourceGiven(self, value);

			self.Owner.PlayerActor.TraitOrDefault<PlayerExperience>()?.GiveExperience(value * ginfo.PlayerExperienceModifier / 100);

			if (ginfo.ShowTicks)
				displayValue += value;

			return count;
		}

		void ITick.Tick(Actor self)
		{
			if (ginfo.ShowTicks && displayValue > 0 && --displayTick <= 0)
			{
				var temp = displayValue;
				if (self.Owner.IsAlliedWith(self.World.RenderPlayer))
					self.World.AddFrameEndTask(w => w.Add(new FloatingText(self.CenterPosition, self.OwnerColor(), FloatingText.FormatCashTick(temp), 30)));
				displayTick = ginfo.TickRate;
				displayValue = 0;
			}
		}

		void INotifyOwnerChanged.OnOwnerChanged(Actor self, Player oldOwner, Player newOwner)
		{
			playerResources = newOwner.PlayerActor.Trait<PlayerResources>();
		}
	}
}
