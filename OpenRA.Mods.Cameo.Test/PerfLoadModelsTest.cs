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
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-EXP-ENG-01 item 4: the planner's field and zone models are built in the loading screen and used at the first replan only when the map reads the same.
	[TestFixture]
	public sealed class PerfLoadModelsTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("
", "
");

		static int Count(string text, string what) => text.Split(new[] { what }, StringSplitOptions.None).Length - 1;

		static readonly CPos[] Cells = [new CPos(1, 1), new CPos(2, 1), new CPos(7, 9)];
		static readonly CPos[] Spreaders = [new CPos(3, 3)];

		[Test]
		public void TheLoadModelIsKeptOnlyWhenBothReadsMatch()
		{
			Assert.That(ExpansionPlannerBotModule.LoadModelStillValid(Cells, [.. Cells], Spreaders, [.. Spreaders]), Is.True);
			Assert.That(ExpansionPlannerBotModule.LoadModelStillValid(Cells, [new CPos(1, 1), new CPos(2, 1)], Spreaders, Spreaders), Is.False, "a valuable cell fewer");
			Assert.That(ExpansionPlannerBotModule.LoadModelStillValid(Cells, [.. Cells, new CPos(8, 9)], Spreaders, Spreaders), Is.False, "a cell grew");
			Assert.That(ExpansionPlannerBotModule.LoadModelStillValid(Cells, Cells, Spreaders, []), Is.False, "a spreader is gone");
			Assert.That(ExpansionPlannerBotModule.LoadModelStillValid(Cells, [Cells[1], Cells[0], Cells[2]], Spreaders, Spreaders), Is.False, "the order is part of the model: ResourceFields reads it");
		}

		[Test]
		public void TheRowIsOffInCodeArmedInTheYamlAndBuildsOnlyAtLoad()
		{
			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("public readonly bool PerfLoadModels = false;"));
			Assert.That(planner, Does.Contain("if (loadModelPending)
					CheckLoadModel();"), "the first use of the field model checks the load model");

			var load = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.LoadModels.cs");
			Assert.That(load, Does.Contain("if (!Info.PerfLoadModels || !player.IsBot || !Info.FieldCoverage || !Info.DriveRefineries || fields != null)
				return;"));
			Assert.That(load, Does.Contain("&& (zoneAnchors == null || RefDemandOn);"), "a zone model is kept only when the replan would build one");
			Assert.That(load, Does.Contain("fields = null;
			zoneAnchors = null;"), "a mismatch drops every model built at load");
			Assert.That(load, Does.Not.Contain("ActorsWithTrait").And.Not.Contain("world.Actors"), "the spreader read stays the one site in ExpansionPlannerBotModule.cs (fog audit count)");

			var expand = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpandFix.cs");
			Assert.That(expand, Does.Contain("SeedAssetIndex();

			WarmModelsAtLoad();"));
			Assert.That(Count(planner, "world.ActorsWithTrait<ISeedableResource>()"), Is.EqualTo(1));
			Assert.That(Count(planner, "var spreaders = SpreaderCells();"), Is.EqualTo(1));

			var refDemand = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.RefDemand.cs");
			Assert.That(refDemand, Does.Contain("if (loadModelBuilding)"), "the zone observer row waits for the first use when built at load");

			var ai = Source("packaging/ai.yaml");
			Assert.That(ai, Does.Contain("		PerfFieldProximity: true
"));
			Assert.That(ai, Does.Contain("PerfLoadModels: true
"));
		}
	}
}
