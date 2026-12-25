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
using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	[TestFixture]
	public class GeneralsBotSightTest
	{
		static readonly Dictionary<string, int> Cash = new() { { "gla", 3500 }, { "usa", 4000 } };

		[Test]
		public void OneGiftPerExpansionFromTheRules()
		{
			// the order carries no amount: the rules decide it, for a building that earns it, while another supply building stands
			Assert.That(GeneralsSkillSetBotModule.Gift(Cash, "usa_normal", true, false, 1), Is.EqualTo(4000));
			Assert.That(GeneralsSkillSetBotModule.Gift(Cash, "gla_toxingeneral", true, false, 2), Is.EqualTo(3500));

			// a second order for the same building pays nothing
			Assert.That(GeneralsSkillSetBotModule.Gift(Cash, "usa_normal", true, true, 1), Is.Zero);

			// the first supply building is no expansion
			Assert.That(GeneralsSkillSetBotModule.Gift(Cash, "usa_normal", true, false, 0), Is.Zero);

			// no building (a start that failed), no rule for the side, no side
			Assert.That(GeneralsSkillSetBotModule.Gift(Cash, "usa_normal", false, false, 1), Is.Zero);
			Assert.That(GeneralsSkillSetBotModule.Gift(Cash, "china_normal", true, false, 1), Is.Zero);
			Assert.That(GeneralsSkillSetBotModule.Gift(Cash, null, true, false, 1), Is.Zero);
		}

		[Test]
		public void TwoNewSupplyBuildingsAreTwoPaymentsAndEachPaysOnce()
		{
			// what ResolveOrder keeps: the ids paid. Two buildings finished before one check are two orders and two payments.
			var paid = new HashSet<uint>();
			var total = 0;
			foreach (var id in new uint[] { 901, 902, 901, 902, 901 })
			{
				var amount = GeneralsSkillSetBotModule.Gift(Cash, "usa_normal", true, paid.Contains(id), 1);
				if (amount > 0)
					paid.Add(id);

				total += amount;
			}

			Assert.That(total, Is.EqualTo(8000));
			Assert.That(paid, Is.EquivalentTo(new uint[] { 901, 902 }));
		}

		[Test]
		public void OnlyAStandingOwnNeverCapturedSupplyCentreEarnsTheCash()
		{
			Assert.That(GeneralsSkillSetBotModule.GiftBuilding(true, true, 0, true), Is.True);

			// destroyed or not placed, owned by someone else, captured (the generation rises with each owner), an economy building
			Assert.That(GeneralsSkillSetBotModule.GiftBuilding(false, true, 0, true), Is.False);
			Assert.That(GeneralsSkillSetBotModule.GiftBuilding(true, false, 0, true), Is.False);
			Assert.That(GeneralsSkillSetBotModule.GiftBuilding(true, true, 1, true), Is.False);
			Assert.That(GeneralsSkillSetBotModule.GiftBuilding(true, true, 2, true), Is.False);
			Assert.That(GeneralsSkillSetBotModule.GiftBuilding(true, true, 0, false), Is.False);
		}

		[Test]
		public void InfantryIsCountedFromWhatWasNotedWhenItWasViewed()
		{
			// no actor behind the sightings: the count cannot ask one, so a move or a death out of view changes nothing
			var home = new CPos(50, 50);
			var viewed = new[]
			{
				new GeneralsSightings.Sighting { Cell = new CPos(60, 50), Infantry = true },
				new GeneralsSightings.Sighting { Cell = new CPos(50, 73), Infantry = true },
				new GeneralsSightings.Sighting { Cell = new CPos(50, 74), Infantry = true },
				new GeneralsSightings.Sighting { Cell = new CPos(51, 51), Infantry = false }
			};

			Assert.That(GeneralsSightings.InfantryNear(viewed, home, 23), Is.EqualTo(2));
			Assert.That(GeneralsSightings.InfantryNear(viewed, home, 24), Is.EqualTo(3));
			Assert.That(GeneralsSightings.InfantryNear(System.Array.Empty<GeneralsSightings.Sighting>(), home, 23), Is.Zero);
		}

		[Test]
		public void ResourcesChangeInMemoryOnlyWithSight()
		{
			var memory = new Dictionary<CPos, int>();
			var cell = new CPos(10, 10);

			// never seen: nothing is known, whatever lies there
			GeneralsSightings.RememberOre(memory, cell, false, 700);
			Assert.That(memory, Is.Empty);

			GeneralsSightings.RememberOre(memory, cell, true, 700);
			Assert.That(memory[cell], Is.EqualTo(700));

			// mined out in the fog: the memory stays
			GeneralsSightings.RememberOre(memory, cell, false, 0);
			Assert.That(memory[cell], Is.EqualTo(700));

			// seen again: the memory follows
			GeneralsSightings.RememberOre(memory, cell, true, 300);
			Assert.That(memory[cell], Is.EqualTo(300));
			GeneralsSightings.RememberOre(memory, cell, true, 0);
			Assert.That(memory, Is.Empty);
		}

		[Test]
		public void TheEnemySideComesFromItsPublicFaction()
		{
			var pack = new HashSet<string> { "usa", "usaair", "gla", "glatoxin", "china" };
			Assert.That(GeneralsSightings.PublicSide("usaair", "usa_side", pack), Is.True);
			Assert.That(GeneralsSightings.PublicSide("glatoxin", "gla_side", pack), Is.True);
			Assert.That(GeneralsSightings.PublicSide("gla", "usa_side", pack), Is.False);

			// a Random pick is not a side until its units are seen; a faction of another pack is never one
			Assert.That(GeneralsSightings.PublicSide("Random", "usa_side", pack), Is.False);
			Assert.That(GeneralsSightings.PublicSide(null, "usa_side", pack), Is.False);
			Assert.That(GeneralsSightings.PublicSide("usarmy", "usa_side", pack), Is.False);
		}

		[Test]
		public void BuildingsStayUntilTheirSpotIsSeenEmpty()
		{
			Assert.That(GeneralsSightings.Forget(true, false, false, 100000), Is.False);
			Assert.That(GeneralsSightings.Forget(true, false, true, 50), Is.True);
			Assert.That(GeneralsSightings.Forget(true, true, true, 0), Is.False);
			Assert.That(GeneralsSightings.Forget(false, false, true, GeneralsSightings.UnitMemory), Is.False);
			Assert.That(GeneralsSightings.Forget(false, false, false, GeneralsSightings.UnitMemory + 1), Is.True);
		}

		[Test]
		public void ASeenUnitShowsItsGeneral()
		{
			Assert.That(GeneralsSightings.Reveals("gla_toxintractor", new string[] { null }, new[] { "~gla_toxingeneral" }, "gla_toxingeneral"), Is.True);
			Assert.That(GeneralsSightings.Reveals("gla_palace", new[] { "techcenter" }, null, "techcenter"), Is.True);
			Assert.That(GeneralsSightings.Reveals("gla_palace", new string[] { null }, null, "gla_palace"), Is.True);
			Assert.That(GeneralsSightings.Reveals("gla_rebel", new string[] { null }, new[] { "!gla_toxingeneral" }, "gla_toxingeneral"), Is.False);
		}
	}
}
