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
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT-WORLD-MODEL-01 step 7 table 1 (row bwm_resource_field_table): the world's one resource-field table and the planner's use of it.
	[TestFixture]
	public sealed class BotMapModelTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string what) => text.Split(new[] { what }, StringSplitOptions.None).Length - 1;

		static readonly FrozenSet<string> Valuable = new[] { "Tiberium", "Gems" }.ToFrozenSet();

		// Two fields (one 8-connected diagonal pair, one far block) given in a scrambled order, plus one spreader.
		static List<CPos> Cells() => [new(10, 10), new(2, 3), new(11, 11), new(2, 2), new(3, 3), new(12, 10)];

		static List<CPos> Spreaders() => [new CPos(20, 20)];

		[Test]
		public void TheTableHoldsExactlyWhatThePerBotBuildHolds()
		{
			var cells = Cells();
			var table = BotResourceFieldTable.Build(Valuable, cells, Spreaders());
			var own = ExpansionPlannerBotModule.ResourceFields(Cells());
			Assert.That(table.Fields.Count, Is.EqualTo(own.Count));
			for (var i = 0; i < own.Count; i++)
				Assert.That(table.Fields[i], Is.EqualTo(own[i]), "field " + i + ": same cells in the same order, so the same id");

			Assert.That(table.Fields[0][0], Is.EqualTo(new CPos(2, 2)), "fields are ordered by their smallest cell");
			Assert.That(table.Spreaders, Is.EqualTo(Spreaders()));
			Assert.That(table.ValuableTypes.SetEquals(Valuable), Is.True);
			Assert.That(table.CellCount, Is.EqualTo(cells.Count));
			Assert.That(table.Ready, Is.True);
			Assert.That(table.Generation, Is.EqualTo(1));
		}

		[Test]
		public void TheDirtyLatchFollowsTheSameRuleAsThePerBotWatch()
		{
			var table = BotResourceFieldTable.Build(Valuable, Cells(), Spreaders());
			table.NoteCellChanged(new CPos(2, 2), "Tiberium");
			Assert.That(table.CellsDirty, Is.False, "a density change on a model cell");
			table.NoteCellChanged(new CPos(40, 40), "Dirt");
			Assert.That(table.CellsDirty, Is.False, "a non-valuable type elsewhere");
			table.NoteCellChanged(new CPos(2, 2), "Dirt");
			Assert.That(table.CellsDirty, Is.True, "a model cell turned into a non-valuable type");
			table.NoteCellChanged(new CPos(2, 2), "Tiberium");
			Assert.That(table.CellsDirty, Is.True, "a latch: never reset");

			var grown = BotResourceFieldTable.Build(Valuable, Cells(), Spreaders());
			grown.NoteCellChanged(new CPos(40, 40), "Gems");
			Assert.That(grown.CellsDirty, Is.True, "a valuable cell appeared outside the model");

			var mined = BotResourceFieldTable.Build(Valuable, Cells(), Spreaders());
			mined.NoteCellChanged(new CPos(3, 3), null);
			Assert.That(mined.CellsDirty, Is.True, "a model cell emptied");
		}

		[Test]
		public void TheWatchEndsOnlyWhenTheLoadIsOverAndEveryReaderHasLetGo()
		{
			var table = BotResourceFieldTable.Build(Valuable, Cells(), Spreaders());
			var stops = 0;
			table.Attach(() => stops++);
			table.Watch();
			table.Watch();
			table.Release();
			Assert.That(stops, Is.EqualTo(0), "one reader still holds it");
			table.Release();
			Assert.That(stops, Is.EqualTo(0), "a planner that has not had its WorldLoaded yet could still take the table");
			Assert.That(table.Listening, Is.True);
			table.LoadFinished();
			Assert.That(stops, Is.EqualTo(1));
			Assert.That(table.Listening, Is.False);
			table.Release();
			table.LoadFinished();
			Assert.That(stops, Is.EqualTo(1), "stopped once");

			var unread = BotResourceFieldTable.Build(Valuable, Cells(), Spreaders());
			var unreadStops = 0;
			unread.Attach(() => unreadStops++);
			unread.LoadFinished();
			Assert.That(unreadStops, Is.EqualTo(1), "a table nobody took stops listening when the load is over");
		}

		[Test]
		public void ThePlannerTakesTheTableOnlyThroughItsOwnRowAndKeepsTheOldPath()
		{
			var load = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.LoadModels.cs");
			Assert.That(load, Does.Contain("var shared = Info.UsesSharedFieldTable"));
			Assert.That(load, Does.Contain("world.WorldActor.TraitsImplementing<IBotMapModel>().FirstOrDefault()?.ResourceFieldsFor(valuable)"));
			Assert.That(load, Does.Contain("var cells = ValuableCells(layer, valuable, world.Map);"), "the per-bot build is the untouched else branch");
			Assert.That(load, Does.Contain("fields = ResourceFields(cells).Select((component, i) => new RefineryField(i, component)).ToList();"));
			Assert.That(load, Does.Contain("LoadModelStillValid(LoadCellsDirty,"), "the validity rule reads the shared latch when the table was taken");
			Assert.That(load, Does.Contain("loadTable.Release();"));

			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("public readonly bool UseSharedFieldTable = false;"));
			Assert.That(planner, Does.Contain("public bool UsesSharedFieldTable => UseSharedFieldTable && PerfLoadModels && FieldCoverage && DriveRefineries;"));
			Assert.That(planner, Does.Contain("internal static List<CPos> SpreaderCellsOf(World world)"));
			Assert.That(planner, Does.Contain("List<CPos> SpreaderCells() => SpreaderCellsOf(world);"));
		}

		[Test]
		public void TheWorldTraitRunsAfterTheResourceLayerAndTheMapActorsAndNeverPublishesAnEmptyTable()
		{
			var model = Source("mods/Cameo/Traits/World/BotMapModel.cs");
			Assert.That(model, Does.Contain("public class BotMapModelInfo : TraitInfo, NotBefore<IResourceLayerInfo>, NotBefore<SpawnMapActorsInfo>"), "the layer fills its content and SpawnMapActors creates the spreaders in their own WorldLoaded");
			Assert.That(model, Does.Contain("if (cells.Count == 0)"), "no valuable cell = no table (the planners build their own)");
			Assert.That(model.IndexOf("if (cells.Count == 0)", StringComparison.Ordinal), Is.LessThan(model.IndexOf("BotResourceFieldTable.Build(valuable, cells,", StringComparison.Ordinal)));
			Assert.That(model, Does.Contain("neutralTable.Seed();\n			neutralTable.Subscribe();"), "the neutral table seeds and subscribes in one step, so either order with SpawnMapActors is covered");
		}

		[Test]
		public void TheWorldTraitBuildsOnlyForPlannersThatReadItAndIsArmedInTheYaml()
		{
			var model = Source("mods/Cameo/Traits/World/BotMapModel.cs");
			Assert.That(model, Does.Contain("public readonly bool ResourceFieldTable01 = false;"));
			Assert.That(model, Does.Contain("if (!info.ResourceFieldTable01)"));
			Assert.That(model, Does.Contain("if (planner == null || !planner.UsesSharedFieldTable)"));
			Assert.That(model, Does.Contain("if (!p.IsBot)"));
			Assert.That(model, Does.Not.Contain("ActorsWithTrait"), "the spreader read stays the one site in ExpansionPlannerBotModule.cs (fog audit count)");
			// GATE3-RES-02: BWM-STEP7 slice 4 (24564402d, M3-c b84fc5bda) seeds the neutral blocker table once at load from the world (map actors); that is the one world walk here.
			Assert.That(model.Split("world.Actors").Length - 1, Is.EqualTo(1), "only the neutral blocker table's load seed walks the world");
			Assert.That(model, Does.Contain("public void Seed()\n\t\t{\n\t\t\tforeach (var a in world.Actors)\n\t\t\t\tConsider(a);\n\t\t}"));

			var ai = Source("packaging/ai.yaml");
			Assert.That(ai, Does.Contain("\tBotMapModel:\n\t\tResourceFieldTable01: true"));
			Assert.That(ai, Does.Contain("UseSharedFieldTable: true"));

			var spec = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools/tests/fixtures/increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(spec, Does.Contain("bwm_resource_field_table: neutral"));
			Assert.That(spec, Does.Contain("bwm_resource_field_table: [perf_exp_load_models]"));
			Assert.That(spec, Does.Contain("    BotMapModel:\n      ResourceFieldTable01: true\n    ExpansionPlannerBotModule:\n      UseSharedFieldTable: true"));
		}

		[Test]
		public void TheNeutralRuleIsTheOldWalksPredicateForEveryCombination()
		{
			for (var bits = 0; bits < 64; bits++)
			{
				bool dead = (bits & 1) != 0, inWorld = (bits & 2) != 0, hasOwner = (bits & 4) != 0, playable = (bits & 8) != 0, space = (bits & 16) != 0, mobile = (bits & 32) != 0;
				var old = !(dead || !inWorld || !hasOwner || playable || !space || mobile);
				Assert.That(StalemateNeutralRules.Qualifies(dead, inWorld, hasOwner, playable, space, mobile), Is.EqualTo(old), "bits " + bits);
			}
		}

		[Test]
		public void TheStalemateBreakerReadsTheNeutralTableAndKeepsTheOldWalk()
		{
			var st = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.Stalemate.cs");
			Assert.That(st, Does.Contain("if (a.IsDead || !a.IsInWorld || a.Owner == null || a.Owner.Playable || a.OccupiesSpace == null\n					|| a.Info.HasTraitInfo<MobileInfo>())"), "the walk's predicate is untouched");
			Assert.That(st, Does.Contain("Dictionary<uint, CPos[]> WalkNeutralBlockers()"));
			Assert.That(st, Does.Contain("stalemateNeutralActors = SharedNeutralBlockers();"));
			Assert.That(st, Does.Contain("stalemateNeutralActors ??= WalkNeutralBlockers();"), "no table, row off or breaker off = the walk");
			Assert.That(st, Does.Contain("if (!Info.UsesSharedNeutralBlockers)"));
			Assert.That(st, Does.Contain("NEUTRAL-BLOCKERS parity"), "DEV: the walk runs beside the copy at the first query");
			Assert.That(st, Does.Contain("StalemateNeutralCacheCA.Save(stalemateNeutralActors)"), "the save cache stays per bot");

			var info = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCAInfo.NeutralBlockers.cs");
			Assert.That(info, Does.Contain("public readonly bool UseSharedNeutralBlockers = false;"));
			Assert.That(info, Does.Contain("public bool UsesSharedNeutralBlockers => UseSharedNeutralBlockers && StalemateBreakerEnabled;"));

			var model = Source("mods/Cameo/Traits/World/BotMapModel.cs");
			Assert.That(model, Does.Contain("public readonly bool NeutralBlockerTable04 = false;"));
			Assert.That(model, Does.Contain("world.ActorAdded += Consider;"));
			Assert.That(model, Does.Contain("world.ActorRemoved += Forget;"), "an owner change is a remove and an add, so both events keep the owner current");
			Assert.That(model, Does.Contain("static bool Qualifies(Actor a) => a.Owner != null && !a.Owner.Playable && StalemateNeutralRules.Qualifies("));

			var ai = Source("packaging/ai.yaml");
			Assert.That(ai, Does.Contain("NeutralBlockerTable04: true"));
			Assert.That(Count(ai, "UseSharedNeutralBlockers: true"), Is.EqualTo(Count(ai, "StalemateBreakerEnabled: true")), "every squad manager that runs the breaker reads the table");

			var spec = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools/tests/fixtures/increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(spec, Does.Contain("bwm_neutral_blockers: neutral"));
			Assert.That(spec, Does.Contain("    BotMapModel:\n      NeutralBlockerTable04: true\n    SquadManagerBotModuleCA:\n      UseSharedNeutralBlockers: true"));
		}

		[Test]
		public void TheSpawnRegionsAreWhatTheScoutsOwnChainReturnedForEveryOwnRegion()
		{
			// Cells in a scrambled definition order, one outside the region space (index -1), two sharing a region, one of them the reader's own start.
			CPos[] cells = [new(40, 40), new(5, 5), new(6, 6), new(90, 90), new(20, 20)];
			int IndexOf(CPos c) => c.X >= 90 ? -1 : c.X / 10;

			for (var own = -1; own <= 5; own++)
			{
				var old = cells.Select(IndexOf).Where(i => i >= 0 && i != own).ToHashSet();
				Assert.That(SpawnRegionRules.RegionsOf(cells, IndexOf, own).SetEquals(old), Is.True, "own " + own);
			}

			Assert.That(SpawnRegionRules.RegionsOf(Array.Empty<CPos>(), IndexOf, 0), Is.Empty, "a map without spawns: no region, as before");
		}

		[Test]
		public void TheScoutReadsTheSpawnTableAndKeepsTheOldRead()
		{
			var sc = Source("mods/Cameo/Traits/BotModules/ScoutBotModule.cs");
			Assert.That(sc, Does.Contain("public bool UsesSharedSpawnCells => UseSharedSpawnCells && EnemySpawnBonus > 0;"));
			Assert.That(sc, Does.Contain("Info.UsesSharedSpawnCells ? world.WorldActor.TraitsImplementing<IBotMapModel>().FirstOrDefault()?.SpawnPoints : null"));
			Assert.That(sc, Does.Contain("enemySpawnRegions = OldEnemySpawnRegions(regions, own);"), "no table or the row off = the old read");
			Assert.That(sc, Does.Contain(".Where(d => d.Value.Value == \"mpspawn\")\n				.Select(d => new ActorReference(d.Value.Value, d.Value).Get<LocationInit>().Value)\n				.Select(regions.IndexOf)\n				.Where(i => i >= 0 && i != own)\n				.ToHashSet();"), "the old chain is untouched");
			Assert.That(sc, Does.Contain("SPAWN-REGIONS parity"), "DEV: the old read runs beside the table at the first query");
			Assert.That(sc, Does.Contain("SPAWN-REGIONS MISMATCH"));

			var model = Source("mods/Cameo/Traits/World/BotMapModel.cs");
			Assert.That(model, Does.Contain("public readonly bool SpawnPointTable03 = false;"));
			Assert.That(model, Does.Contain("if (d.Value.Value == SpawnRegionRules.SpawnActor)"));
			Assert.That(model, Does.Contain("new ActorReference(d.Value.Value, d.Value).Get<LocationInit>().Value"), "the scout's own cell expression");
			Assert.That(SpawnRegionRules.SpawnActor, Is.EqualTo("mpspawn"));

			var ai = Source("packaging/ai.yaml");
			Assert.That(ai, Does.Contain("SpawnPointTable03: true"));
			Assert.That(Count(ai, "UseSharedSpawnCells: true"), Is.EqualTo(Count(ai, "EnemySpawnBonus: 20000")), "every scout that uses the spawn bonus reads the table");

			var spec = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools/tests/fixtures/increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(spec, Does.Contain("bwm_spawn_points: neutral"));
			Assert.That(spec, Does.Contain("    BotMapModel:\n      SpawnPointTable03: true\n    ScoutBotModule:\n      UseSharedSpawnCells: true"));
		}
	}
}
