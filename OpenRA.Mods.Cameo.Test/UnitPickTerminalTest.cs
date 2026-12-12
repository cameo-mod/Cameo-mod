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

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// R3 (c): the terminal result set of a unit-pick opportunity, its merge rule and the refusal mapping.
	[TestFixture]
	public sealed class UnitPickTerminalTest
	{
		[Test]
		public void TheSetIsTheBriefsElevenResults()
		{
			Assert.That(UnitPickTerminal.All, Is.EquivalentTo(new[]
			{
				"no_queue", "queue_unavailable", "no_buildable", "native_limit", "none_affordable", "reserve_held",
				"policy_filtered", "no_demand", "deferred", "emitted", "rejected",
			}));
			Assert.That(UnitPickTerminal.IsTerminal("emitted"), Is.True);
			Assert.That(UnitPickTerminal.IsTerminal("queued"), Is.False, "the old pick label is not a terminal");
		}

		[Test]
		public void AnEmittedOrderWinsOverAnyHoldOrRefusalOfTheSameOpportunity()
		{
			var r = UnitPickTerminal.Merge(UnitPickTerminal.Emitted, UnitPickTerminal.ReserveHeld);
			Assert.That(r, Is.EqualTo(UnitPickTerminal.Emitted));
			Assert.That(UnitPickTerminal.Merge(UnitPickTerminal.Rejected, UnitPickTerminal.Emitted), Is.EqualTo(UnitPickTerminal.Emitted));
		}

		[Test]
		public void OtherwiseTheLaterResultStandsAndANullKeepsTheEarlier()
		{
			Assert.That(UnitPickTerminal.Merge(UnitPickTerminal.Rejected, UnitPickTerminal.NoneAffordable), Is.EqualTo(UnitPickTerminal.NoneAffordable));
			Assert.That(UnitPickTerminal.Merge(UnitPickTerminal.Deferred, null), Is.EqualTo(UnitPickTerminal.Deferred));
			Assert.That(UnitPickTerminal.Merge(null, null), Is.Null);
		}

		[Test]
		public void AnAllRefusedFillEndsRejectedNotNoBuildable()
		{
			// Sonnet FIX FIRST: a fill whose candidates were all refused one by one reaches PickEmpty with refused > 0; that is "rejected", not "no_buildable".
			var s = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.DecisionLog.cs")).Replace("\r\n", "\n");
			Assert.That(s, Does.Contain("NoteTerminal(refused > 0 ? UnitPickTerminal.Rejected : UnitPickTerminal.NoBuildable);"));
		}

		[Test]
		public void TheRefusalReasonsMapToTheirTerminal()
		{
			Assert.That(UnitPickTerminal.OfRefusal("headroom"), Is.EqualTo(UnitPickTerminal.NativeLimit));
			Assert.That(UnitPickTerminal.OfRefusal("capturer"), Is.EqualTo(UnitPickTerminal.NativeLimit));
			Assert.That(UnitPickTerminal.OfRefusal("aircraft"), Is.EqualTo(UnitPickTerminal.NativeLimit));
			Assert.That(UnitPickTerminal.OfRefusal("afford_cash"), Is.EqualTo(UnitPickTerminal.ReserveHeld), "reserve_held is the legacy label of the cash hold");
			Assert.That(UnitPickTerminal.OfRefusal("some_build_rule"), Is.EqualTo(UnitPickTerminal.PolicyFiltered));
		}
	}
}
