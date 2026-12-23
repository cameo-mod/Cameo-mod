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

using System.Collections.Generic;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	// The Salvage order and its voice. Retail: right-clicking a salvage crate with a SALVAGER in the selection
	// issues MSG_DO_SALVAGE (CommandXlat.cpp 136-165 canSelectionSalvage, 1816-1829) and plays the unit's VoiceSalvage (365, 400-402); the order itself "is intentionally set up to
	// mimic the moveto" (GameLogicDispatch.cpp 774-786). Here a crate is collected by a Move onto its cell and the unit answers with its Move voice, because Mobile only targets terrain
	// and answers Move first. This trait adds a "Salvage" order that a crate actor accepts (only for a unit that carries Salvager, and not under force-attack, as retail), resolves
	// it as the same move Mobile makes for a Move order, and answers it with the Salvage voice phrase. Mobile answers no phrase for an order string it does not know, so this trait
	// is asked and wins. The crate's own SalvageCrateAction still runs when the unit enters the cell.
	[Desc("Adds the retail Salvage order: a right-click on a salvage crate moves the unit onto it and plays the Salvage voice phrase. Needs Salvager and Mobile on the same actor.")]
	public class GeneralsSalvageOrderInfo : ConditionalTraitInfo, Requires<SalvagerInfo>, Requires<MobileInfo>
	{
		[VoiceReference]
		[Desc("Voice phrase played for the Salvage order (retail VoiceSalvage).")]
		public readonly string Voice = "Salvage";

		[Desc("Cursor shown over a salvage crate. The pack has no salvage cursor sequence yet, so the move cursor stands in.")]
		public readonly string Cursor = "move";

		[Desc("Order priority; above Mobile's move order (4) so a crate under the cursor is read as a crate and not as the cell below it.")]
		public readonly int OrderPriority = 5;

		public override object Create(ActorInitializer init) { return new GeneralsSalvageOrder(init.Self, this); }
	}

	public class GeneralsSalvageOrder : ConditionalTrait<GeneralsSalvageOrderInfo>, IIssueOrder, IResolveOrder, IOrderVoice
	{
		public const string OrderId = "Salvage";

		readonly Mobile mobile;

		public GeneralsSalvageOrder(Actor self, GeneralsSalvageOrderInfo info)
			: base(info)
		{
			mobile = self.Trait<Mobile>();
		}

		// The rules, kept apart from the engine calls so a test can exercise them.
		// An actor target that is a live salvage crate, and no force-attack (retail: not isInForceAttackMode).
		public static bool Accepts(bool targetIsActor, bool targetIsDead, bool targetIsSalvageCrate, bool forceAttack)
		{
			return targetIsActor && !targetIsDead && targetIsSalvageCrate && !forceAttack;
		}

		// The voice phrase for an order string: the Salvage phrase for the Salvage order, nothing for any other order, and nothing when no phrase is set.
		public static string ChoosePhrase(string orderString, string voice)
		{
			return orderString == OrderId && !string.IsNullOrEmpty(voice) ? voice : null;
		}

		IEnumerable<IOrderTargeter> IIssueOrder.Orders
		{
			get
			{
				if (IsTraitDisabled)
					yield break;

				yield return new SalvageOrderTargeter(Info);
			}
		}

		Order IIssueOrder.IssueOrder(Actor self, IOrderTargeter order, in Target target, bool queued)
		{
			if (order.OrderID != OrderId)
				return null;

			return new Order(order.OrderID, self, target, queued);
		}

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (order.OrderString != OrderId || IsTraitDisabled || mobile.IsTraitDisabled)
				return;

			if (!order.Target.IsValidFor(self))
				return;

			// The same move Mobile makes for a Move order (Mobile.ResolveOrder, "Move"): the cell under the crate, eight cells near enough, the nearest movable cell if it is blocked.
			var cell = self.World.Map.Clamp(self.World.Map.CellContaining(order.Target.CenterPosition));
			if (!mobile.Info.LocomotorInfo.MoveIntoShroud && !self.Owner.Shroud.IsExplored(cell))
				return;

			mobile.ClearResponsiveStopRequest();
			self.QueueActivity(order.Queued, mobile.MoveTo(cell, 8, null, true, mobile.Info.TargetLineColor));
			self.ShowTargetLines();
		}

		string IOrderVoice.VoicePhraseForOrder(Actor self, Order order)
		{
			if (IsTraitDisabled)
				return null;

			return ChoosePhrase(order.OrderString, Info.Voice);
		}

		sealed class SalvageOrderTargeter : IOrderTargeter
		{
			readonly GeneralsSalvageOrderInfo info;

			public SalvageOrderTargeter(GeneralsSalvageOrderInfo info)
			{
				this.info = info;
			}

			public string OrderID => OrderId;
			public int OrderPriority => info.OrderPriority;
			public bool IsQueued { get; private set; }

			public bool TargetOverridesSelection(Actor self, in Target target, List<Actor> actorsAt, CPos xy, TargetModifiers modifiers)
			{
				return true;
			}

			public bool CanTarget(Actor self, in Target target, ref TargetModifiers modifiers, ref string cursor)
			{
				var isActor = target.Type == TargetType.Actor;
				if (!Accepts(isActor, isActor && target.Actor.IsDead, isActor && target.Actor.Info.HasTraitInfo<SalvageCrateActionInfo>(), modifiers.HasModifier(TargetModifiers.ForceAttack)))
					return false;

				IsQueued = modifiers.HasModifier(TargetModifiers.ForceQueue);
				cursor = info.Cursor;
				return true;
			}
		}
	}
}
