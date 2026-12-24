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
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class TargetPrioWithdrawalGateTest
	{
		[Test]
		public void RecallDropsQueuedAttackBeforeArbitration()
		{
			var manager = typeof(SquadManagerBotModuleCA);
			var type = manager.Assembly.GetType("OpenRA.Mods.CA.Traits.TargetPrioSquadState", true);
			var state = Activator.CreateInstance(type, true);
			var order = (Order)RuntimeHelpers.GetUninitializedObject(typeof(Order));
			var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			type.GetField("Pending").SetValue(state, new Dictionary<Actor, Order> { [actor] = order });
			Assert.That(SquadManagerBotModuleCA.TpWithdrawn(order), Is.False);
			manager.GetMethod("CancelQueued", BindingFlags.Static | BindingFlags.NonPublic)
				.Invoke(null, new object[] { state, new TargetPrioLedger() });
			Assert.That(SquadManagerBotModuleCA.TpWithdrawn(order), Is.True);

			// A withdrawn order must need neither a live lease registry nor a budget.
			const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
			var bot = (ModularBot)RuntimeHelpers.GetUninitializedObject(typeof(ModularBot));
			var plan = typeof(ModularBot).GetMethod("GateEvaluate", Flags)
				.Invoke(bot, new object[] { "squad", false, order, null });
			Assert.That(plan.GetType().GetProperty("Gated").GetValue(plan), Is.Null);
			Assert.That(plan.GetType().GetProperty("Withdrawn").GetValue(plan), Is.True);
			Assert.That(plan.GetType().GetProperty("Members").GetValue(plan), Is.Empty);
			typeof(ModularBot).GetMethod("GateRecord", Flags).Invoke(bot, new[] { plan });
			Assert.That(bot.StaleOrders, Is.Zero);
		}
	}
}
