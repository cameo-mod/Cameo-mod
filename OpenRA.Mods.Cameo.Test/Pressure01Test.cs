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
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// PRESSURE-01 (USER playtest 12-07, 1v1 Nuclear Winter: no early raid, a team order stuck in Gather for 6728 ticks). The raid admission on the real package
	/// (RaidPackage), the explicit raider demand, and the close of an order with no squad or no progress (TeamLeadCA.GatherStall).
	/// </summary>
	[TestFixture]
	public class Pressure01Test
	{
		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void TheOldRuleRefusedEqualValueRaidersThatTheRealPackageAdmits()
		{
			// An army of 3000 with a 25% cap (750): three raiders of 300 never fit (900), but the cheapest raider costs 160.
			Assert.That(ArmyPlanCA.HarassAllowsByValue(0, 0, 3000, 300, 25, 3), Is.False, "the old rule");
			Assert.That(RaidPackage.Allows(0, 0, 3000, 300, 25, 3, 160, out var package, out var cap), Is.True);
			Assert.That(package, Is.EqualTo(300 + 2 * 160));
			Assert.That(cap, Is.EqualTo((3000 + 2 * 160) * 25 / 100), "the army grows by the missing raiders too");
		}

		[Test]
		public void ThePackageStillHoldsTheCap()
		{
			Assert.That(RaidPackage.Allows(0, 0, 1000, 300, 25, 3, 160, out var package, out var cap), Is.False);
			Assert.That(package, Is.EqualTo(620));
			Assert.That(cap, Is.EqualTo(330));
		}

		[Test]
		public void ARaidWithItsMinimumIsAskedTheSustainedCapOnly()
		{
			Assert.That(RaidPackage.Allows(900, 3, 4000, 100, 25, 3, 160, out var package, out _), Is.True);
			Assert.That(package, Is.EqualTo(1000), "no missing units");
			Assert.That(RaidPackage.Allows(900, 3, 4000, 101, 25, 3, 160, out _, out _), Is.False, "1001 > 1000");
		}

		[Test]
		public void NoCapAndUnknownPriceKeepTheirOldMeaning()
		{
			Assert.That(RaidPackage.Allows(99999, 9, 10, 900, 100, 3, 0, out _, out _), Is.True, "100 = no cap");
			Assert.That(RaidPackage.MissingUnitValue(300, 0), Is.EqualTo(300), "unknown cheapest price: the candidate");
			Assert.That(RaidPackage.MissingUnitValue(100, 160), Is.EqualTo(160), "the candidate may no longer be buildable");
			Assert.That(RaidPackage.MissingUnitValue(300, 160), Is.EqualTo(160));
		}

		[Test]
		public void TheDemandIsTheMissingRaidersLessTheOnesAlreadyRequested()
		{
			Assert.That(RaidPackage.Missing(0, 3), Is.EqualTo(2));
			Assert.That(RaidPackage.Missing(2, 3), Is.EqualTo(0), "the candidate is the third");
			Assert.That(RaidPackage.Missing(5, 3), Is.EqualTo(0));
			Assert.That(RaidPackage.Missing(0, 0), Is.EqualTo(0), "no minimum");
			Assert.That(RaidPackage.Demand(0, 3, 0), Is.EqualTo(2));
			Assert.That(RaidPackage.Demand(0, 3, 1), Is.EqualTo(1));
			Assert.That(RaidPackage.Demand(0, 3, 5), Is.EqualTo(0));
			Assert.That(RaidPackage.Demand(2, 3, 0), Is.EqualTo(0));
		}

		[Test]
		public void AnOrderWithNoSquadIsClosedAfterTheEmptyTicks()
		{
			Assert.That(TeamLeadCA.GatherStall(1000, -1, 500, 900, 600, 2400), Is.Null, "it has units");
			Assert.That(TeamLeadCA.GatherStall(1500, 1000, -1, -1, 600, 2400), Is.Null, "empty for 500");
			Assert.That(TeamLeadCA.GatherStall(1600, 1000, -1, -1, 600, 2400), Is.EqualTo("no_squads"));
		}

		[Test]
		public void AnOrderHeldBelowTheBarWithoutProgressIsClosed()
		{
			Assert.That(TeamLeadCA.GatherStall(3000, -1, 100, 700, 600, 2400), Is.Null, "2300 without progress");
			Assert.That(TeamLeadCA.GatherStall(3100, -1, 100, 700, 600, 2400), Is.EqualTo("no_progress"));
			Assert.That(TeamLeadCA.GatherStall(3001, -1, 3000, 100, 600, 2400), Is.Null);
			Assert.That(TeamLeadCA.GatherStall(5400, -1, 3000, 100, 600, 2400), Is.EqualTo("no_progress"));
			Assert.That(TeamLeadCA.GatherStall(9000, -1, -1, 700, 600, 2400), Is.Null, "not held for the bar: the other rules apply");
		}

		[Test]
		public void TheOrderTracksTheEmptyClockAndTheBestArrivedValue()
		{
			var order = new TeamLeadOrder(1, "leader", new WPos(0, 0, 0), new WPos(40000, 0, 0), 5, 0);
			order.TrackGather(100, 5, 1000);
			Assert.That(order.EmptySince, Is.EqualTo(-1));
			Assert.That(order.ProgressTick, Is.EqualTo(100));
			order.TrackGather(200, 4, 900);
			Assert.That(order.ProgressTick, Is.EqualTo(100), "a lower value is no progress");
			order.TrackGather(300, 4, 1200);
			Assert.That(order.ProgressTick, Is.EqualTo(300));
			Assert.That(order.BestArrivedValue, Is.EqualTo(1200));
			order.TrackGather(400, 0, 0);
			order.TrackGather(500, 0, 0);
			Assert.That(order.EmptySince, Is.EqualTo(400), "the clock starts once");
			order.TrackGather(600, 2, 0);
			Assert.That(order.EmptySince, Is.EqualTo(-1), "units came back");
		}

		[Test]
		public void RefusedIdleRaidersAreNotCountedAsAskedAndNeverCoverThePackage()
		{
			// The ask is the missing raiders less the requested and in-production ones only; an idle raider in the pool (also the candidate itself) is not subtracted again.
			Assert.That(RaidPackage.Demand(0, 3, 0), Is.EqualTo(2), "candidate counted once, by Missing");
			Assert.That(RaidPackage.Demand(0, 3, 1), Is.EqualTo(1), "one in production");
			var pkg = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.RaidPackage.cs");
			Assert.That(pkg, Does.Not.Contain("unitsHangingAroundTheBase"), "the pool never reduces the ask");
		}

		[Test]
		public void ANewPhaseRestartsTheProgressTrack()
		{
			var order = new TeamLeadOrder(1, "leader", new WPos(0, 0, 0), new WPos(40000, 0, 0), 5, 0);
			order.MakeGatherOnly();
			order.TrackGather(100, 0, 0);
			order.TrackGather(200, 0, 0);
			Assert.That(order.EmptySince, Is.EqualTo(100));
			order.Promote(300, new WPos(50000, 0, 0), 0);
			Assert.That(order.EmptySince, Is.EqualTo(-1), "the new phase starts a new empty clock");
			Assert.That(order.ProgressTick, Is.EqualTo(-1));
			order.TrackGather(300, 3, 500);
			Assert.That(order.ProgressTick, Is.EqualTo(300));
			order.BeginPincer(900, new WPos(1, 0, 0), new WPos(2, 0, 0));
			Assert.That(order.ProgressTick, Is.EqualTo(-1), "the pincer restarts the track");
			Assert.That(order.BestArrivedValue, Is.EqualTo(-1));
			// a rally or pincer hold has no push bar: its hold starts at the phase start (IssueTick 900)
			Assert.That(TeamLeadCA.GatherStall(900 + 2399, -1, 900, 900, 600, 2400), Is.Null);
			Assert.That(TeamLeadCA.GatherStall(900 + 2400, -1, 900, 900, 600, 2400), Is.EqualTo("no_progress"));
		}

		[Test]
		public void TheSwitchesAreOffInCodeArmedForEverySquadManagerAndTheRowsExist()
		{
			var info = new SquadManagerBotModuleCAInfo();
			Assert.That(info.PressureRaidPackage, Is.False);
			Assert.That(info.PressureGatherStall, Is.False);
			Assert.That(AblationIds.PressureRaidPackage, Is.EqualTo("pr_raid_package"));
			Assert.That(AblationIds.PressureGatherStall, Is.EqualTo("pr_gather_stall"));
			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			var armedPackage = Regex.Matches(yaml, @"(?m)^\t\tPressureRaidPackage: true$").Count;
			var armedStall = Regex.Matches(yaml, @"(?m)^\t\tPressureGatherStall: true$").Count;
			var harassCap = Regex.Matches(yaml, @"(?m)^\t\tHarassCapEnabled: true$").Count;
			Assert.That(armedPackage, Is.EqualTo(harassCap), "armed wherever the harass cap is");
			Assert.That(armedStall, Is.EqualTo(harassCap));
		}

		[Test]
		public void TheModuleGatesOnTheSwitchAndTheRowAndRequestsTheMissingRaiders()
		{
			var bots = "OpenRA.Mods.CA/Traits/BotModules/";
			var pkg = RepoFile(bots + "SquadManagerBotModuleCA.RaidPackage.cs");
			Assert.That(pkg, Does.Contain("internal bool PressureRaidPackageOn => Info.PressureRaidPackage && !ablatePressureRaidPackage.Off(Player, AblationIds.PressureRaidPackage);"));
			Assert.That(pkg, Does.Contain("requester.RequestUnitProduction(bot, pick.Name);"));
			var pipeline = RepoFile(bots + "SquadManagerBotModuleCA.Pipeline02.cs");
			Assert.That(pipeline, Does.Contain("if (PressureRaidPackageOn)\n\t\t\t\treturn RaidPackageAdmits(bot, raid, raiders,"));
			var team = RepoFile(bots + "SquadManagerBotModuleCA.TeamLead.cs");
			Assert.That(team, Does.Contain("internal bool TeamLeadGatherStallOn => TeamLeadOn && Info.PressureGatherStall && !ablatePressureGatherStall.Off(Player, AblationIds.PressureGatherStall);"));
			Assert.That(team, Does.Contain("if (cancel == null && TeamLeadGatherStallOn)"), "rally-only and pincer orders are covered too");
		}
	}
}
