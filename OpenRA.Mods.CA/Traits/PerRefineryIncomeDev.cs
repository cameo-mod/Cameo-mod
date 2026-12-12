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

#if CAMEO_DEV_LOGGING
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// M8-0b G1 (DEV only): the per-refinery income measure. Attached ONCE to the player actor (dev/logging.yaml, Player:), so each delivery
	/// reaches this trait once. The engine calls every owned INotifyResourceAccepted per delivery (Refinery.cs:85-90), so a trait on each
	/// refinery would count N times. Shadow: nothing reads the book for a decision.
	/// </summary>
	public class PerRefineryIncomeDevInfo : TraitInfo
	{
		public readonly int WindowTicks = 250;

		public override object Create(ActorInitializer init) => new PerRefineryIncomeDev(this);
	}

	public class PerRefineryIncomeDev : INotifyResourceAccepted
	{
		readonly PerRefineryIncomeDevInfo info;
		readonly PerRefineryIncomeBook<Actor> book;

		public PerRefineryIncomeDev(PerRefineryIncomeDevInfo info)
		{
			this.info = info;
			book = new PerRefineryIncomeBook<Actor>(info.WindowTicks);
		}

		public PerRefineryIncomeBook<Actor> Book => book;

		public PerRefineryIncomeDevInfo Info => info;

		void INotifyResourceAccepted.OnResourceAccepted(Actor self, Actor refinery, string resourceType, int count, int value)
		{
			var tick = self.World.WorldTick;
			book.AddDelivery(refinery, tick, value, count);
			Log.Write("debug", $"eco_income_refinery refinery={refinery.ActorID} tick={tick} resource={resourceType} count={count} value={value} weight=0");
		}
	}
}
#endif
