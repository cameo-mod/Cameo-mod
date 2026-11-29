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
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// RAID-ROUTE-01 slice S2 (design note 2.2): formation and counting. The eight cap tests of the note run against the pure RaidRouteFormation.Pick; source pins cover the wiring (switch off in code, ablation id,
	/// squad type outside the HarassCap base, no yaml arming before S4).
	/// </summary>
	[TestFixture]
	public sealed class RaidRouteS2Test
	{
		static readonly RaidFormationParams P = new(3000, 3, 150, 1, 9000, 500, 1500);

		static RaidPoolUnit U(uint id, int value, int speed = 100) => new(id, value, speed);

		static RaidFormationState New(int tick, long army, long pool = 0, int live = 0, int lastEnd = -1, params int[] first) =>
			new(tick, live, lastEnd, first, RaidRouteFormation.FormNew, false, pool, army);

		static string Bots(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods", "CA", "Traits", "BotModules", file)).Replace("\r\n", "\n");

		[Test]
		public void T1_FirstSquadFormsBelowTheCapByCount()
		{
			var pool = new[] { U(1, 300), U(2, 300), U(3, 300) };
			Assert.That(RaidRouteFormation.Pick(P, New(3000, 900), pool), Is.EqualTo(new uint[] { 1, 2, 3 }));
		}

		[Test]
		public void T2_ExtraUnitNeedsTheCapAboveTheExemptFirstSquad()
		{
			var live = New(4000, 6000, 900, 1, -1, 300, 300, 300);
			var four = RaidRouteFormation.Pick(P with { SquadSize = 4 }, live with { RefillSquadCount = 3, RefillIsFirstSquad = true }, new[] { U(4, 300) });
			Assert.That(four, Is.EqualTo(new uint[] { 4 }));
			var big = RaidRouteFormation.Pick(P with { SquadSize = 4 }, live with { RefillSquadCount = 3, RefillIsFirstSquad = true }, new[] { U(5, 1000) });
			Assert.That(big, Is.Empty);
		}

		[Test]
		public void T3_SecondSquadIsNotExemptWhileTheFirstIsLive()
		{
			var live = New(10000, 2000, 900, 1, -1, 300, 300, 300);
			Assert.That(RaidRouteFormation.Pick(P with { MaxSquadsEarly = 2 }, live, new[] { U(7, 300), U(8, 300), U(9, 300) }), Is.Empty);
		}

		[Test]
		public void T4_AfterTheWholeFirstSquadIsLostAndTheCooldownTheNextOneIsExemptAgain()
		{
			var pool = new[] { U(1, 300), U(2, 300), U(3, 300) };
			Assert.That(RaidRouteFormation.Pick(P, New(5000, 900, 0, 0, 4000), pool), Is.Empty, "cooldown");
			Assert.That(RaidRouteFormation.Pick(P, New(5500, 900, 0, 0, 4000), pool).Count, Is.EqualTo(3));
		}

		[Test]
		public void T5_SquadSizeFiveExemptsOnlyTheFirstThree()
		{
			var pool = Enumerable.Range(1, 5).Select(i => U((uint)i, 300)).ToArray();
			Assert.That(RaidRouteFormation.Pick(P with { SquadSize = 5 }, New(3000, 1500), pool), Is.EqualTo(new uint[] { 1, 2, 3 }), "units 4-5 are refused by the cap");
			Assert.That(RaidRouteFormation.Pick(P with { SquadSize = 5 }, New(3000, 20000), pool).Count, Is.EqualTo(5));
		}

		[Test]
		public void T6_TheDenominatorIncludesTheRaidUnitsAlreadyPeeled()
		{
			// Idle pool 4000 + raid pool 900 = army 4900: 900 + 0.15 x 4000 = 1500 admits a 300 unit; an army that excluded the raid units (4000) would give 900 + 0.15 x 3100 = 1365, still admits; use a tight case.
			var live = New(4000, 1000, 900, 1, -1, 300, 300, 300) with { RefillSquadCount = 3, RefillIsFirstSquad = true };
			Assert.That(RaidRouteFormation.Pick(P with { SquadSize = 4 }, live, new[] { U(4, 300) }), Is.Empty, "army 1000: 900 + 0.15 x 100 < 1200");
			Assert.That(RaidRouteFormation.Pick(P with { SquadSize = 4 }, live with { ArmyValue = 3000 }, new[] { U(4, 300) }), Is.EqualTo(new uint[] { 4 }));
		}

		[Test]
		public void T7_SwitchOffMeansNoSquadIsEverFormed()
		{
			var info = Bots("SquadManagerBotModuleCAInfo.RaidRoute.cs");
			Assert.That(info, Does.Contain("public readonly bool UseRaidRoute = false;"));
			var module = Bots("SquadManagerBotModuleCA.RaidRoute.cs");
			Assert.That(module, Does.Contain("internal bool RaidRouteOn => Info.UseRaidRoute && !ablateRaidRoute.Off(Player, AblationIds.RaidRoute);"));
			Assert.That(module, Does.Contain("if (!RaidRouteOn || !BotPeriod.CarryDue("));
			Assert.That(Bots("BotModuleLogic/AblationIds.RaidRoute.cs"), Does.Contain("public const string RaidRoute = \"raid_route\";"));
			Assert.That(Bots("SquadManagerBotModuleCA.cs"), Does.Contain("RaidRouteFormTick(bot);"));
		}

		[Test]
		public void T8_PartialLossRefillStaysExemptByCount()
		{
			// Two of three left (values 300, 300), army far below the cap: the refill to three is allowed; a fourth would need the inequality.
			var live = New(6000, 900, 600, 1, -1, 300, 300) with { RefillSquadCount = 2, RefillIsFirstSquad = true };
			Assert.That(RaidRouteFormation.Pick(P, live, new[] { U(9, 300) }), Is.EqualTo(new uint[] { 9 }));
			Assert.That(RaidRouteFormation.Pick(P with { SquadSize = 4 }, live, new[] { U(9, 300), U(10, 300) }), Is.EqualTo(new uint[] { 9 }), "unit 10 is the fourth: refused by the cap");
		}

		[Test]
		public void PickScoreIsExactAndTiesFallToTheLowerId()
		{
			Assert.That(RaidRouteFormation.Better(U(1, 300, 200), U(2, 300, 100), 500), Is.True);
			Assert.That(RaidRouteFormation.Better(U(2, 300, 100), U(1, 300, 100), 500), Is.False);
			Assert.That(RaidRouteFormation.Better(U(1, 300, 100), U(2, 300, 100), 500), Is.True);
			// exponent 1000: speed per cost; the cheap slower unit wins (100/100 > 150/300).
			Assert.That(RaidRouteFormation.Better(U(1, 100, 100), U(2, 300, 150), 1000), Is.True);
			// exponent 0: the fastest only.
			Assert.That(RaidRouteFormation.Better(U(2, 900, 150), U(1, 100, 100), 0), Is.True);
		}

		[Test]
		public void SquadTypeIsOutsideTheHarassCapBaseAndNothingArmsItYet()
		{
			Assert.That(Bots("SquadManagerBotModuleCA.Pipeline02.cs"), Does.Contain("SquadCAType.RaidRoute => ArmySquadKind.Domain,"));
			Assert.That(Bots("SquadManagerBotModuleCA.HarassCap.cs"), Does.Contain("q.Type is SquadCAType.Support or SquadCAType.RaidRoute"));
			Assert.That(Bots("Squads/SquadCA.cs"), Does.Contain("RaidRoute }"));
			var formation = Bots("Squads/RaidRouteFormation.cs");
			foreach (var banned in new[] { "World", "Random", "DateTime", "Stopwatch", "TickCount", "Actors", "FindActors", "Trait<", "BlockedByActor", "IPathFinder", "FrozenActor", "CanBeViewedByPlayer" })
				Assert.That(formation, Does.Not.Contain(banned), banned);
		}
	}
}
