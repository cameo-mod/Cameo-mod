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

using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	// The original (ZeroHour FactionBuilding.ini, DemoTrapUpdate): DefaultProximityMode = Yes, and the buttons
	// Command_SetDemoTrapProximityDetonation and Command_SetDemoTrapManualDetonation switch it (OK_FOR_MULTI_SELECT).
	// Manual mode here revokes nothing but the nearness weapon: Detonate (deploy) and death still set the trap off.

	/// <summary>The two mode orders, kept apart from the game so they can be tested.</summary>
	public static class GeneralsDemoTrapRules
	{
		public const string ManualOrder = "GeneralsDemoTrapManual";
		public const string NearnessOrder = "GeneralsDemoTrapNearness";

		/// <summary>True for manual, false for nearness, null for any other order.</summary>
		public static bool? Manual(string order)
		{
			return order == ManualOrder ? true : order == NearnessOrder ? false : null;
		}
	}

	[Desc("A demolition trap that can be told to wait for its owner: in manual mode it grants a condition that switches its nearness weapon off.")]
	public sealed class GeneralsDemoTrapModeInfo : TraitInfo
	{
		[Desc("Condition granted while the trap waits for its owner.")]
		[GrantedConditionReference]
		public readonly string ManualCondition = "trap-manual";

		public override object Create(ActorInitializer init) { return new GeneralsDemoTrapMode(this); }
	}

	public sealed class GeneralsDemoTrapMode : IResolveOrder, ISync
	{
		readonly GeneralsDemoTrapModeInfo info;
		int token = Actor.InvalidConditionToken;

		// The mode decides whether the trap's nearness weapon fires, so it is part of the sync hash.
		[VerifySync]
		public bool Manual => token != Actor.InvalidConditionToken;

		public GeneralsDemoTrapMode(GeneralsDemoTrapModeInfo info)
		{
			this.info = info;
		}

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			var manual = GeneralsDemoTrapRules.Manual(order.OrderString);
			if (manual == true && token == Actor.InvalidConditionToken)
				token = self.GrantCondition(info.ManualCondition);
			else if (manual == false && token != Actor.InvalidConditionToken)
				token = self.RevokeCondition(token);
		}
	}

	[Desc("A trap mode button (original: Proximity Fuse, Manual Control). It acts at once on the selected traps, or on all of",
		"your traps when none is selected.")]
	public sealed class GeneralsDemoTrapModePowerInfo : SupportPowerInfo
	{
		[Desc("True for the Manual Control button, false for the Proximity Fuse button.")]
		public readonly bool Manual = false;

		public override object Create(ActorInitializer init) { return new GeneralsDemoTrapModePower(init.Self, this); }
	}

	public sealed class GeneralsDemoTrapModePower : SupportPower
	{
		readonly GeneralsDemoTrapModePowerInfo info;

		public GeneralsDemoTrapModePower(Actor self, GeneralsDemoTrapModePowerInfo info)
			: base(self, info)
		{
			this.info = info;
		}

		public override void SelectTarget(Actor self, string order, SupportPowerManager manager)
		{
			var world = self.World;
			var owner = self.Owner;
			var traps = world.Selection.Actors
				.Where(a => a.Owner == owner && a.IsInWorld && !a.IsDead && a.TraitOrDefault<GeneralsDemoTrapMode>() != null)
				.ToArray();
			if (traps.Length == 0)
				traps = world.ActorsHavingTrait<GeneralsDemoTrapMode>().Where(a => a.Owner == owner && a.IsInWorld && !a.IsDead).ToArray();

			var mode = info.Manual ? GeneralsDemoTrapRules.ManualOrder : GeneralsDemoTrapRules.NearnessOrder;
			foreach (var trap in traps)
				world.IssueOrder(new Order(mode, trap, false));
		}
	}
}
