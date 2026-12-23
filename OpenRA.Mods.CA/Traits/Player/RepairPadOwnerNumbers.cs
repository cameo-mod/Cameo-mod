#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Globalization;
using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// REPAIR-QUEUE-HUMAN-01: the four numbers of a depot's queue. Every client must use the same ones, and a bot's learned values
	// exist only on the host, so they travel as one order.
	public readonly record struct RepairPadNumbers(int MaxWait, int Margin, int PadLimit, int Cooldown)
	{
		public const string OrderName = "SetRepairPadNumbers";

		public static readonly RepairPadNumbers Defaults = new(
			RepairDispatch.PriorMaxWaitTicks, RepairDispatch.PriorMarginTicks, RepairDispatch.PriorPadLimitTicks, RepairDispatch.PriorCooldownTicks);

		// The learnable ranges (tools/ai/learnables.yaml, ranks 468-471).
		public RepairPadNumbers Clamped() => new(
			Math.Clamp(MaxWait, RepairDispatch.MinMaxWaitTicks, RepairDispatch.MaxMaxWaitTicks),
			Math.Clamp(Margin, RepairDispatch.MinMarginTicks, RepairDispatch.MaxMarginTicks),
			Math.Clamp(PadLimit, RepairDispatch.MinPadLimitTicks, RepairDispatch.MaxPadLimitTicks),
			Math.Clamp(Cooldown, RepairDispatch.MinCooldownTicks, RepairDispatch.MaxCooldownTicks));

		public string Encode() => string.Join(",", new[] { MaxWait, Margin, PadLimit, Cooldown }.Select(v => v.ToString(CultureInfo.InvariantCulture)));

		// False = not four whole numbers; the caller keeps what it has.
		public static bool TryParse(string text, out RepairPadNumbers numbers)
		{
			numbers = Defaults;
			var parts = text?.Split(',');
			if (parts is not { Length: 4 })
				return false;

			var values = new int[4];
			for (var i = 0; i < 4; i++)
				if (!int.TryParse(parts[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out values[i]))
					return false;

			numbers = new RepairPadNumbers(values[0], values[1], values[2], values[3]).Clamped();
			return true;
		}
	}

	[TraitLocation(SystemActors.Player)]
	[Desc("The queue numbers of this player's repair depots. Only a bot changes them, by its own order; everybody else keeps the defaults.")]
	public class RepairPadOwnerNumbersInfo : TraitInfo<RepairPadOwnerNumbers> { }

	public class RepairPadOwnerNumbers : IResolveOrder, ISync
	{
		[VerifySync]
		int maxWait = RepairPadNumbers.Defaults.MaxWait;

		[VerifySync]
		int margin = RepairPadNumbers.Defaults.Margin;

		[VerifySync]
		int padLimit = RepairPadNumbers.Defaults.PadLimit;

		[VerifySync]
		int cooldown = RepairPadNumbers.Defaults.Cooldown;

		public RepairPadNumbers Current => new(maxWait, margin, padLimit, cooldown);

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (order.OrderString != RepairPadNumbers.OrderName || !self.Owner.IsBot || !RepairPadNumbers.TryParse(order.TargetString, out var numbers))
				return;

			maxWait = numbers.MaxWait;
			margin = numbers.Margin;
			padLimit = numbers.PadLimit;
			cooldown = numbers.Cooldown;
		}
	}
}
