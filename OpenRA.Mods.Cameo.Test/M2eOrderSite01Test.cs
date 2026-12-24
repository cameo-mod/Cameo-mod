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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	// M2E-ORDER-SITE-01: the two squad order sites that ordered a unit without the squad manager's lease (order_gate.strict_squad_would_drop above zero).
	[TestFixture]
	public sealed class M2eOrderSite01Test
	{
		const string Bots = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void AUnitThatLeftTheSquadLeavesAllThreeLists()
		{
			var fresh = new HashSet<int> { 1, 9 };
			var waiting = new HashSet<int> { 2, 8 };
			var rearming = new HashSet<int> { 3, 7 };
			AirSquadSets.KeepMembers(new[] { 1, 2, 3, 4 }, fresh, waiting, rearming);

			Assert.That(fresh, Is.EquivalentTo(new[] { 1 }));
			Assert.That(waiting, Is.EquivalentTo(new[] { 2 }));
			Assert.That(rearming, Is.EquivalentTo(new[] { 3 }), "a member keeps its place, a member in no list is not added");
		}

		[Test]
		public void AnEmptySquadKeepsNobody()
		{
			var waiting = new HashSet<int> { 5 };
			AirSquadSets.KeepMembers(Array.Empty<int>(), new HashSet<int>(), waiting, new HashSet<int>());
			Assert.That(waiting, Is.Empty);
		}

		[Test]
		public void EmptyListsReadNoMembers()
		{
			static IEnumerable<int> Never()
			{
				Assert.Fail("the members were read");
				yield return 0;
			}

			AirSquadSets.KeepMembers(Never(), new HashSet<int>(), new HashSet<int>(), new HashSet<int>());
		}

		[Test]
		public void TheAirAttackCleansItsListsBeforeItCountsOrOrders()
		{
			var air = Source(Bots + "Squads/States/AirStatesCA.cs");
			var keep = air.IndexOf("AirSquadSets.KeepMembers(owner.Units.Select(u => u.Actor), owner.NewUnits, owner.WaitingUnits, owner.RearmingUnits);", StringComparison.Ordinal);
			Assert.That(keep, Is.GreaterThan(0));
			Assert.That(keep, Is.LessThan(air.IndexOf("owner.WaitingUnits.Count()", StringComparison.Ordinal)));
			Assert.That(keep, Is.LessThan(air.IndexOf("foreach (var a in owner.WaitingUnits.OrderBy(a => a.ActorID))", StringComparison.Ordinal)));
		}

		[Test]
		public void ASquadResponseHoldsTheLeaseBeforeEveryOrder()
		{
			var fire = Source(Bots + "SquadManagerBotModuleCA.SquadFire.cs");
			var start = fire.IndexOf("void RunFireResponse(", StringComparison.Ordinal);
			var run = fire[start..fire.IndexOf("static void FireOrder(", start, StringComparison.Ordinal)];
			var held = run.IndexOf("if (response.Squad != null && !PoolLeaseOk(leases, actor))\n\t\t\t\t{\n\t\t\t\t\tReturnFireMember(response, member);\n\t\t\t\t\tcontinue;", StringComparison.Ordinal);
			Assert.That(held, Is.GreaterThan(run.IndexOf("BotUnitLeases.IsClaimedByOther(leases, actor, LeaseOwner)", StringComparison.Ordinal)), "a unit another module holds is skipped, never taken");
			Assert.That(held, Is.LessThan(run.IndexOf("FireOrder(bot,", StringComparison.Ordinal)));
		}
	}
}
