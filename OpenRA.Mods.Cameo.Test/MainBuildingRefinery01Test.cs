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
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>MAIN-BUILDING-REFINERY-01 (row main_building_drop_off_01): a main building with the Refinery trait is a drop-off point and never the refinery of a field.</summary>
	[TestFixture]
	public sealed class MainBuildingRefinery01Test
	{
		static readonly ActorInfo Refinery = new("refinery", new RefineryInfo());
		static readonly ActorInfo Yard = new("yard", new BaseBuildingInfo());
		static readonly ActorInfo MainWithRefinery = new("main", new RefineryInfo(), new BaseBuildingInfo());

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");
		static string Planner(string part = "") => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule" + part + ".cs");

		[Test]
		public void OnlyAMainBuildingWithTheRefineryTraitChanges()
		{
			Assert.That(MainBuildingRefinery.CountsAsFieldRefinery(Refinery, true), Is.True, "a real refinery serves");
			Assert.That(MainBuildingRefinery.CountsAsFieldRefinery(MainWithRefinery, true), Is.False, "drop-off only");
			Assert.That(MainBuildingRefinery.CountsAsFieldRefinery(Yard, true), Is.False, "a yard without the trait never served");

			Assert.That(MainBuildingRefinery.CountsAsFieldRefinery(Refinery, false), Is.True);
			Assert.That(MainBuildingRefinery.CountsAsFieldRefinery(MainWithRefinery, false), Is.True, "row off: as before");
			Assert.That(MainBuildingRefinery.CountsAsFieldRefinery(Yard, false), Is.False);

			Assert.That(MainBuildingRefinery.IsMainBuilding(MainWithRefinery), Is.True);
			Assert.That(MainBuildingRefinery.IsMainBuilding(Refinery), Is.False);
			Assert.That(MainBuildingRefinery.IsMainBuilding(Yard), Is.False);
		}

		[Test]
		public void TheOpeningLastsUntilTheFirstRealRefinery()
		{
			Assert.That(MainBuildingRefinery.Opening(true, false), Is.True, "only the main building");
			Assert.That(MainBuildingRefinery.Opening(true, true), Is.False, "a refinery has stood, also when it is lost later");
			Assert.That(MainBuildingRefinery.Opening(false, false), Is.False, "the other factions and row off: unchanged");
			Assert.That(MainBuildingRefinery.Opening(false, true), Is.False);
		}

		// Without a world: every field-refinery count of the planner asks the one question, so the coverage model, its cached rebuild and the DEV comparison read the same list.
		[Test]
		public void EveryFieldRefineryCountAsksTheSameQuestion()
		{
			var planner = Planner();
			Assert.That(planner, Does.Contain("NoteFieldRefinery(servesField);\n\t\t\t\t\tif (servesField)\n\t\t\t\t\t\trefineryCells.Add(a.Location);"));
			Assert.That(planner, Does.Contain("if (servesField && Info.FieldCoverage)\n\t\t\t\t\t{\n\t\t\t\t\t\trefineryTiles.Add("), "cells, tiles and docks keep one index");

			const string Walk = "foreach (var tp in world.ActorsWithTrait<Refinery>())\n\t\t\t{\n\t\t\t\tvar a = tp.Actor;\n"
				+ "\t\t\t\tif (a.Owner != player || a.IsDead || !a.IsInWorld || !CountsAsFieldRefinery(a.Info))";
			Assert.That(planner, Does.Contain(Walk));
			Assert.That(Planner(".CoverageCache"), Does.Contain(Walk));
			Assert.That(Planner(".RefDemand"), Does.Contain("if (!CountsAsFieldRefinery(a.Info))\n\t\t\t\t\tcontinue;\n\n\t\t\t\tcells.Add(a.Location);"), "own and allied alike");
			Assert.That(Planner(".ExpandFix"), Does.Contain("if (!own && CountsAsFieldRefinery(a.Info))\n\t\t\t\tinto.AllyRefineries.Add(a);"), "the team-served test of a crawl goal");
			Assert.That(Planner(".SlaveMinerField01"), Does.Contain("player.IsAlliedWith(a.Owner) && CountsAsFieldRefinery(a.Info)\n"), "a miner field is not served by a main building either");
			Assert.That(Planner(".SiteLadder"), Does.Contain("if (CountsAsFieldRefinery(info))\n\t\t\t\tt.Refinery = true;"));
			Assert.That(Planner(".RefineryFirst01"), Does.Contain("builder.RefineryFirstArmed && !MainBuildingOpening)"));
		}

		// From the second expansion on the deployed main building was taken for a delivered refinery and its yard got no record.
		[Test]
		public void ADeployedMainBuildingStillOpensItsYardRecord()
		{
			var txn = Planner(".ExpRefTxn");
			var receipt = txn.IndexOf("if (refineryTxn.Count > 0 && CountsAsFieldRefinery(a.Info) && ExpRefTxnOn)", StringComparison.Ordinal);
			var open = txn.IndexOf("refineryTxn.Open(a.ActorID, mcvId, a.Location, site, team, world.WorldTick);", StringComparison.Ordinal);
			Assert.That(receipt, Is.GreaterThanOrEqualTo(0));
			Assert.That(open, Is.GreaterThan(receipt));
		}

		[Test]
		public void TheRowIsOffInCodeResolvedAtLoadAndArmedOnce()
		{
			Assert.That(AblationIds.MainBuildingDropOff01, Is.EqualTo("main_building_drop_off_01"));
			Assert.That(new ExpansionPlannerBotModuleInfo().MainBuildingDropOffOnly, Is.False, "off in code");
			Assert.That(Planner(".LatchLoad"), Does.Contain("_ = ablateMainBuildingDropOff.Off(player, AblationIds.MainBuildingDropOff01);"), "never first read from the add hook");
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), @"\n\t\tMainBuildingDropOffOnly: true\n").Count, Is.EqualTo(1));
		}
	}
}
