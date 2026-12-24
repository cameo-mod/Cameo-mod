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

using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class UpgradeRoleValue01Test
	{
		static long Weapon(bool armed, long held, long queued, bool producer)
		{
			var user = new UpgradeRoleIndexCA.User("scout", UpgradeRole.Air, 1500, armed, ["Aircraft"]);
			var link = new UpgradeRoleIndexCA.Link(user, UpgradeEffect.Firepower, 15);
			var plan = UpgradeValueCA.Planned(user.Cost, 5, 100, producer);
			return UpgradeValueCA.Score(UpgradeValueCA.Benefit(link, held, queued, plan, 1000, 1000), 2500, 1500, 1);
		}

		[Test]
		public void AirNeedsOwnedOrQueuedUsers()
		{
			Assert.That(Weapon(true, 0, 0, false), Is.Zero);
			Assert.That(Weapon(false, 3000, 1500, true), Is.Zero);
			Assert.That(Weapon(true, 0, 0, true), Is.Zero);
			Assert.That(Weapon(true, 0, 1500, false), Is.Positive);
			Assert.That(UpgradeValueCA.Weight(250, 250), Is.EqualTo(250));
			Assert.That(UpgradeValueCA.Weight(4000, 4000), Is.EqualTo(4000));
			Assert.That(UpgradeValueCA.Weight(1500, 2000), Is.EqualTo(3000));
		}

		[Test]
		public void UnlockUsesArmyShare()
		{
			var horizon = UpgradeValueCA.Planned(500, 10, 100, true, 9000);
			Assert.That(horizon, Is.EqualTo(900));
			Assert.That(UpgradeValueCA.Planned(500, 10, 100, true, 0), Is.EqualTo(50));
			Assert.That(UpgradeValueCA.Score(horizon * 100, 2500, 1500, 1), Is.GreaterThan(Weapon(true, 3000, 0, false)));
		}

		[Test]
		public void AirArmourNeedsCombatAircraft()
		{
			var shuttle = new UpgradeRoleIndexCA.User("shuttle", UpgradeRole.Air, 6000, false, ["Aircraft"], EmptyTransport: true);
			var gunship = shuttle with { Armed = true, EmptyTransport = false };
			var medic = new UpgradeRoleIndexCA.User("medic", UpgradeRole.Infantry, 400, true, ["Infantry"], Support: true);
			Assert.That(UpgradeValueCA.Present(shuttle, 1, 1), Is.False);
			Assert.That(UpgradeValueCA.Present(medic, 1, 0), Is.True);
			Assert.That(UpgradeValueCA.Present(gunship, 0, 0), Is.False);
			Assert.That(UpgradeValueCA.Present(gunship, 1, 0), Is.True);
			Assert.That(UpgradeValueCA.Present(gunship, 0, 1), Is.True);
			Assert.That(UpgradeValueCA.WithUsers(600, true, false, false), Is.Zero);
			Assert.That(UpgradeValueCA.WithUsers(600, true, false, true), Is.EqualTo(600));
		}

		[Test]
		public void BuyOnlyForAnActualLinkedUser()
		{
			var truck = new UpgradeRoleIndexCA.User("oretruck", UpgradeRole.Harvester, 1400, false, []);
			var shuttle = truck with { Role = UpgradeRole.Air, EmptyTransport = true };
			var item = new UpgradeServiceCA.Candidate("upgrade", 2500, 1);
			int Pick(UpgradeRoleIndexCA.User user, int held, int queued) => UpgradeServiceCA.Choose(
				[item with { RoleValue = UpgradeValueCA.WithUsers(600, true, false,
					UpgradeValueCA.Present(user, held, queued)) }], new HashSet<string>(), false);

			Assert.That(Pick(truck, 1, 0), Is.Zero, "War Economy");
			Assert.That(Pick(truck with { Role = UpgradeRole.Building }, 0, 1), Is.Zero);
			Assert.That(Pick(shuttle, 1, 0), Is.EqualTo(-1));
			Assert.That(Pick(shuttle with { Armed = true, EmptyTransport = false }, 0, 1), Is.Zero);
			Assert.That(Pick(truck with { Role = UpgradeRole.Infantry, Support = true }, 1, 0), Is.Zero);
			Assert.That(Pick(truck, 0, 0), Is.EqualTo(-1));
		}

		[Test]
		public void StaliniumCannotStartOnOneOreTruckAlone()
		{
			var truck = new UpgradeRoleIndexCA.User("oretruck", UpgradeRole.Harvester, 1400, false, []);
			var tank = truck with { Role = UpgradeRole.Vehicle, Armed = true };
			var medic = truck with { Role = UpgradeRole.Infantry, Support = true };
			var armor = UpgradeValueCA.CombatRole(new UpgradeRoleIndexCA.Link(tank, UpgradeEffect.Armour, 10));
			var economy = UpgradeValueCA.CombatRole(new UpgradeRoleIndexCA.Link(truck, UpgradeEffect.Speed, 10));
			var held = UpgradeValueCA.Present(truck, 1, 0);
			Assert.That(UpgradeValueCA.CanOpen(economy, held, false), Is.True);
			Assert.That(UpgradeValueCA.WithUsers(100, true, false, UpgradeValueCA.CanOpen(armor, held, false)), Is.Zero);
			Assert.That(UpgradeValueCA.CanOpen(armor, held, UpgradeValueCA.Present(tank, 0, 1)), Is.True);
			Assert.That(UpgradeValueCA.CanOpen(armor, held, UpgradeValueCA.Present(medic, 1, 0)), Is.True);
			Assert.That(UpgradeValueCA.WithUsers(100, true, true, false), Is.EqualTo(100));
		}

		[TestCase(true, false)]
		[TestCase(false, true)]
		public void SupplyChinookAloneCannotOpenCombatCountermeasures(bool armed, bool support)
		{
			var hook = new UpgradeRoleIndexCA.User("usahook", UpgradeRole.Harvester, 1, armed, [], support);
			var fighter = hook with { Role = UpgradeRole.Air, Armed = true };
			var combat = UpgradeValueCA.CombatRole(new UpgradeRoleIndexCA.Link(fighter, UpgradeEffect.Armour, 10));
			var present = UpgradeValueCA.Present(hook, 1, 0);
			Assert.That(present, Is.True);
			Assert.That(UpgradeValueCA.CanOpen(false, present, false), Is.True, "economy still has a user");
			Assert.That(UpgradeValueCA.WithUsers(100, true, false, UpgradeValueCA.CanOpen(combat, present, false)), Is.Zero);
			var source = System.IO.File.ReadAllText(System.IO.Path.Combine(System.AppContext.BaseDirectory, "source",
				"mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.UpgradeValue.cs"));
			Assert.That(source, Does.Contain("armedOrSupport |= unit.Role != UpgradeRole.Harvester && (unit.Armed || unit.Support);"));
		}

		[Test]
		public void OnlyUnknownGetsLegacyAdmissionAndTierNeverGetsZero()
		{
			var item = new UpgradeServiceCA.Candidate("upgrade", 2500, 1);
			var none = new HashSet<string>();
			int Pick(bool known, bool tier) => UpgradeServiceCA.Choose(
				[item with { TierUnlock = tier, RoleValue = UpgradeValueCA.WithUsers(0, known, tier, false) }], none, false);
			Assert.That(Pick(true, false), Is.EqualTo(-1));
			Assert.That(Pick(true, true), Is.Zero);
			Assert.That(Pick(false, false), Is.Zero);
		}

		[Test]
		public void StrongGroundBenefitWinsAndZeroWaits()
		{
			var none = new HashSet<string>();
			var air = new UpgradeServiceCA.Candidate("air", 2500, 1, 0, true) { RoleValue = 0 };
			var ground = new UpgradeServiceCA.Candidate("ground", 2500, 1) { RoleValue = Weapon(true, 9000, 0, false) };
			Assert.That(UpgradeServiceCA.Choose([air], none, false), Is.EqualTo(-1));
			Assert.That(UpgradeServiceCA.Choose([air with { RoleValue = null }], none, false), Is.Zero);
			air = air with { RoleValue = Weapon(true, 0, 1500, true) };
			Assert.That(UpgradeServiceCA.Choose([air, ground], none, false), Is.EqualTo(1));
			Assert.That(UpgradeServiceCA.BestBid([ground, air]), Is.Zero);
			Assert.That(UpgradeServiceCA.Choose([ground, air with { Cost = 0, RoleValue = null }], none, false), Is.EqualTo(1));
		}
	}
}
