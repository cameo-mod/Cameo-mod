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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-UB-01 census (row ub_visit_census, design PERF_UB_CENSUS_01_DESIGN_01 706b9fb6): the unit builder's own-actor walks read one per-tick census over the own-asset
	// index. Each site keeps its filters and swaps only its source: Unit + Stowed for the IPositionable walks (Fable G1 Option A; dead Stowed entries skipped, Fable N2),
	// Unit + Building for the world.Actors walks. Off in code, armed for genericbot, needs the index; DEV parity row ub_census_parity (with the Stowed gap, Fable N1).
	[TestFixture]
	public sealed class PerfUbCensus01Test
	{
		const string Unit = "mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Section(string text, string start, string end)
		{
			var a = text.IndexOf(start, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), start);
			var b = text.IndexOf(end, a, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), end);
			return text[a..b];
		}

		[Test]
		public void PositionableIsUnitPlusLiveStowed()
		{
			var census = new OwnUnitCensus<string>();
			census.Begin(5);
			census.AddUnit("tank", "tank", false, true);
			census.AddUnit("killed", "tank", true, true);
			census.AddStowed("rider", false);
			census.AddStowed("deadrider", true);
			census.AddBuilding("fact", "fact", false, true, false);

			Assert.That(census.Positionable, Is.EquivalentTo(new[] { "tank", "killed", "rider" }),
				"a Unit entry is positionable dead or alive (the trait walk yields it until its dispose); a live Stowed entry counts; a dead Stowed entry does not (N2)");
			Assert.That(census.Positionable, Does.Not.Contain("fact"), "a building is not positionable");
			Assert.That(census.StowedDeadSkipped, Is.EqualTo(1), "Fable ruling 1: the skipped dead passenger is counted for the parity row");
			census.Begin(6);
			Assert.That(census.StowedDeadSkipped, Is.EqualTo(0), "per build");
		}

		[Test]
		public void InWorldIsUnitPlusBuildingAndCountsTheLiveByName()
		{
			var census = new OwnUnitCensus<string>();
			census.Begin(9);
			census.AddUnit("e1a", "e1", false, true);
			census.AddUnit("e1b", "e1", false, true);
			census.AddUnit("e1dead", "e1", true, true);
			census.AddUnit("e1out", "e1", false, false);
			census.AddStowed("e1rider", false);
			census.AddBuilding("powr", "powr", false, true, false);
			census.AddBuilding("both", "both", false, true, true);
			census.AddBuilding("sold", "powr", false, false, false);

			Assert.That(census.InWorld, Is.EquivalentTo(new[] { "e1a", "e1b", "e1dead", "powr" }),
				"in-world units (the site filters IsDead) and in-world buildings; no stowed unit, no building twice");
			Assert.That(census.AliveInWorld("e1"), Is.EqualTo(2), "alive and in the world only");
			Assert.That(census.AliveInWorld("powr"), Is.EqualTo(1), "a building counts by name too (UnitLimits over world.Actors)");
			Assert.That(census.AliveInWorld("none"), Is.EqualTo(0));
		}

		[Test]
		public void TheCensusIsRebuiltPerTick()
		{
			var census = new OwnUnitCensus<string>();
			Assert.That(census.Tick, Is.EqualTo(-1));
			census.Begin(3);
			census.AddUnit("a", "a", false, true);
			census.Begin(4);
			Assert.That(census.Tick, Is.EqualTo(4));
			Assert.That(census.Builds, Is.EqualTo(2));
			Assert.That(census.Positionable, Is.Empty);
			Assert.That(census.InWorld, Is.Empty);
			Assert.That(census.AliveInWorld("a"), Is.EqualTo(0));
		}

		[Test]
		public void OffInCodeArmedForGenericbotWithTheIndex()
		{
			var u = Source(Unit);
			Assert.That(AblationIds.UnitVisitCensus, Is.EqualTo("ub_visit_census"));
			Assert.That(u, Does.Contain("public readonly bool UnitVisitCensus = false;"));
			Assert.That(u, Does.Contain("if (!switchesActive || !Info.UnitVisitCensus || ablateVisitCensus.Off(player, AblationIds.UnitVisitCensus))\n\t\t\t\t\treturn false;"));
			Assert.That(u, Does.Contain("return censusAssets != null && censusAssets.Armed;"), "the index not armed = every site keeps its walk");

			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml.Split("UnitVisitCensus: true").Length - 1, Is.EqualTo(1));
			var generic = yaml.IndexOf("\tUnitBuilderBotModuleCA@generic:", StringComparison.Ordinal);
			var armed = yaml.IndexOf("\t\tUnitVisitCensus: true", generic, StringComparison.Ordinal);
			var next = generic + 1 + System.Text.RegularExpressions.Regex.Match(yaml.Substring(generic + 1), "\n\t[^\t\n]").Index;
			Assert.That(armed, Is.GreaterThan(generic), "inside the @generic block");
			Assert.That(armed, Is.LessThan(next), "before the next trait block");

			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(switches, Does.Contain("  ub_visit_census: [own_asset_index]"));
			Assert.That(switches, Does.Contain("  ub_visit_census: neutral"));
			Assert.That(switches, Does.Contain("  ub_visit_census:                   # PERF-UB-01 census."));
			Assert.That(switches, Does.Contain("    UnitBuilderBotModuleCA:\n      UnitVisitCensus: true\n"));
		}

		[Test]
		public void TheCensusReadsUnitPlusStowedAndBuildingsAndNoWorldWalk()
		{
			var u = Source(Unit);
			var build = Section(u, "OwnUnitCensus<Actor> Census()", "/// <summary>The source of a world.Actors walk");
			Assert.That(build, Does.Contain("if (unitCensus.Tick == world.WorldTick)\n\t\t\t\treturn unitCensus;"), "once per world tick");
			Assert.That(build, Does.Contain("censusAssets.Of(OwnAssetClass.Unit)"));
			Assert.That(build, Does.Contain("censusAssets.Of(OwnAssetClass.Stowed)"), "the census reads Unit + Stowed (Fable G1 Option A)");
			Assert.That(build, Does.Contain("unitCensus.AddStowed(a, a.IsDead);"), "a dead Stowed entry is skipped (Fable N2)");
			Assert.That(build, Does.Contain("censusAssets.Of(OwnAssetClass.Building)"));
			Assert.That(build, Does.Not.Contain("world.Actors"), "no world walk in the census build");
			Assert.That(build, Does.Not.Contain("ActorsHavingTrait"), "no trait walk in the census build");
			Assert.That(build, Does.Not.Contain("Version"), "keyed on the world tick, not the index Version (S23 items 9/10)");

			Assert.That(u, Does.Contain("IEnumerable<Actor> OwnInWorld() => CensusOn ? Census().InWorld : world.Actors;"));
			Assert.That(u, Does.Contain("IEnumerable<Actor> OwnPositionable() => CensusOn ? Census().Positionable : world.ActorsHavingTrait<IPositionable>();"));
			Assert.That(u, Does.Contain("CensusOn ? Census().AliveInWorld(name) : world.Actors.Count(a => !a.IsDead && a.Owner == player && a.Info.Name == name);"));
		}

		[Test]
		public void EverySiteReadsThroughTheCensusSources()
		{
			var u = Source(Unit);
			Assert.That(Section(u, "List<string> UnitMixDeficitQueues()", "UnitMixFloorCA.Deficits("), Does.Contain("foreach (var a in OwnPositionable())\n\t\t\t\tif (a.Owner == player && !a.IsDead && a.IsInWorld)"), ":857 unit mix");
			Assert.That(Section(u, "void CapturerArmyCounts(", "lastCapturerCompletionTick = capturerCountsTick;"), Does.Contain("foreach (var actor in OwnInWorld().Where(actor => actor.Owner == player && !actor.IsDead && actor.IsInWorld))"), ":1074 capturers");
			Assert.That(Section(u, "bool LimitHeadroomAdmits(", "return headroom > 0;"), Does.Contain("headroom = limit - OwnAliveInWorldCount(name);"), ":2549 headroom");
			Assert.That(Section(u, "bool OffensivePoolNeedsReplenish()", "return alive < Info.ReserveArmyFloor;"), Does.Contain("foreach (var a in OwnInWorld())"), ":2832 offensive pool");
			Assert.That(Section(u, "bool ComputeUnitSideSaturated()", "bool UnitLimitReached("), Does.Contain("foreach (var a in OwnInWorld())"), ":2884 owned by name");
			Assert.That(u, Does.Contain("OwnAliveInWorldCount(name) >= Info.UnitLimits[name])"), ":2953 limit");
			Assert.That(u, Does.Contain("var myUnits = OwnPositionable()\n\t\t\t\t.Where(a => a.Owner == player)"), ":3063 share pick");
			Assert.That(u, Does.Contain("var owned = OwnPositionable().Where(a => a.Owner == player)"), ":3252 counter pick");
			// GATE3-RES-02: R3 (f99abd655) moved the roll-deficit walk inside its once-per-world-tick cache (one level deeper); both shapes are the census walk.
			var roleWalks = u.Split("foreach (var a in OwnPositionable())\n\t\t\t{\n\t\t\t\tif (a.IsDead || a.Owner != player)\n\t\t\t\t\tcontinue;").Length - 1;
			var rollWalks = u.Split("foreach (var a in OwnPositionable())\n\t\t\t\t{\n\t\t\t\t\tif (a.IsDead || a.Owner != player)\n\t\t\t\t\t\tcontinue;").Length - 1;
			Assert.That(roleWalks, Is.EqualTo(1), ":3145 role mix");
			Assert.That(rollWalks, Is.EqualTo(1), ":3554 roll deficits (inside the R3 per-tick cache)");

			// No own walk is left at a site: the only world walks of these shapes are the fallbacks and the DEV parity check.
			var release = System.Text.RegularExpressions.Regex.Replace(u, @"\[System\.Diagnostics\.Conditional\(""CAMEO_DEV_LOGGING""\)\]\n\t\tvoid CensusParityLog\(\).*?\n\t\t}\n", "", System.Text.RegularExpressions.RegexOptions.Singleline);
			Assert.That(release.Split("ActorsHavingTrait<IPositionable>()").Length - 1, Is.EqualTo(1), "only OwnPositionable's fallback");
			Assert.That(release.Split("world.Actors.Count(a => !a.IsDead && a.Owner == player && a.Info.Name == name)").Length - 1, Is.EqualTo(1), "only OwnAliveInWorldCount's fallback");
			Assert.That(release, Does.Not.Contain("foreach (var a in world.Actors)"), "no own world.Actors loop outside the parity check");
		}

		[Test]
		public void TheDevParityRowCoversCargoAndTheKnownGap()
		{
			var u = Source(Unit);
			var parity = Section(u, "void CensusParityLog()", "void IBotTick.BotTick(IBot bot)");
			Assert.That(u, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid CensusParityLog()"), "DEV only");
			Assert.That(parity, Does.Contain("if (unitCensus.Builds % 250 != 1)"), "every 250th build");
			Assert.That(parity, Does.Contain("ub_census_parity"));
			Assert.That(parity, Does.Contain("positionable={positionableWrong}"), "the positionable walks count cargo, so the cargo case is compared");
			Assert.That(parity, Does.Contain("if (!a.IsInWorld && !stowedIds.Contains(a.ActorID))\n\t\t\t\t\tstowedGap++;"), "Fable N1: the known Stowed gap is its own number");
			Assert.That(parity, Does.Contain("stowed_gap={stowedGap}"));
			Assert.That(new[] { "inworld=", "byname=", "positionable=", "stowed_gap=", "stowed=" }.All(parity.Contains), Is.True);
			Assert.That(parity, Does.Contain("stowed_dead={unitCensus.StowedDeadSkipped}"), "Fable ruling 1: the :3063/:3252 delta stays visible");
		}

		// Fable rulings on 88079b0d: the declared deviations are said in the row comment, and G2 is pinned: the census reads exactly the Unit, Stowed and Building lists,
		// so an own in-world actor of no such class is in no source and no site counts one.
		[Test]
		public void TheDeclaredDeviationsAreStatedAndG2IsPinned()
		{
			var row = Source("mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.UbVisitCensus.cs");
			Assert.That(row, Does.Contain("passenger killed this tick before its dispose"), "ruling 1");
			Assert.That(row, Does.Contain("once-per-tick snapshot"), "ruling 3");
			Assert.That(row, Does.Contain("G2: an own in-world actor that is neither a unit nor a building is not in the census; no site counts one."), "ruling 4");

			var build = Section(Source(Unit), "OwnUnitCensus<Actor> Census()", "/// <summary>The source of a world.Actors walk");
			var reads = build.Split("censusAssets.Of(").Length - 1;
			Assert.That(reads, Is.EqualTo(3), "the census reads exactly three index lists");
			Assert.That(build, Does.Not.Contain("world.Actors"), "no world walk in the census build");
		}
	}
}
