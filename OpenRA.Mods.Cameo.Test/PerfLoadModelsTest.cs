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
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string what) => text.Split(new[] { what }, StringSplitOptions.None).Length - 1;

		static readonly CPos[] Spreaders = [new CPos(3, 3)];

		[Test]
		public void TheLoadModelIsKeptOnlyWhenNothingTheModelReadsChanged()
		{
			Assert.That(ExpansionPlannerBotModule.LoadModelStillValid(false, true, Spreaders, [.. Spreaders]), Is.True);
			Assert.That(ExpansionPlannerBotModule.LoadModelStillValid(true, true, Spreaders, Spreaders), Is.False, "a cell entered or left the model's cell set");
			Assert.That(ExpansionPlannerBotModule.LoadModelStillValid(false, false, Spreaders, Spreaders), Is.False, "the runtime resource map has other valuable types");
			Assert.That(ExpansionPlannerBotModule.LoadModelStillValid(false, true, Spreaders, []), Is.False, "a spreader is gone");
			Assert.That(ExpansionPlannerBotModule.LoadModelStillValid(false, true, Spreaders, [new CPos(4, 3)]), Is.False, "a spreader moved");
		}

		[Test]
		public void OnlyACellEnteringOrLeavingTheModelBreaksIt()
		{
			Assert.That(ExpansionPlannerBotModule.CellChangeBreaksModel(cellInModel: true, emptied: true, valuableType: false), Is.True, "a model cell was mined out");
			Assert.That(ExpansionPlannerBotModule.CellChangeBreaksModel(cellInModel: false, emptied: true, valuableType: false), Is.False, "an unrelated cell emptied");
			Assert.That(ExpansionPlannerBotModule.CellChangeBreaksModel(cellInModel: true, emptied: false, valuableType: true), Is.False, "density change on a model cell");
			Assert.That(ExpansionPlannerBotModule.CellChangeBreaksModel(cellInModel: false, emptied: false, valuableType: true), Is.True, "a spreader grew a valuable cell");
			Assert.That(ExpansionPlannerBotModule.CellChangeBreaksModel(cellInModel: false, emptied: false, valuableType: false), Is.False, "a non-valuable type elsewhere");
			Assert.That(ExpansionPlannerBotModule.CellChangeBreaksModel(cellInModel: true, emptied: false, valuableType: false), Is.True, "a model cell turned into a non-valuable type without passing through empty");
		}

		[Test]
		public void TheRowIsOffInCodeArmedInTheYamlAndBuildsOnlyAtLoad()
		{
			var planner = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(planner, Does.Contain("public readonly bool PerfLoadModels = false;"));
			Assert.That(planner, Does.Contain("if (loadModelPending)\n\t\t\t\t\tCheckLoadModel();"), "the first use of the field model checks the load model");

			var load = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.LoadModels.cs");
			Assert.That(load, Does.Contain("if (!Info.PerfLoadModels || !player.IsBot || !Info.FieldCoverage || !Info.DriveRefineries || fields != null)\n\t\t\t\treturn;"));
			Assert.That(load, Does.Contain("&& (zoneAnchors == null || RefDemandOn);"), "a zone model is kept only when the replan would build one");
			Assert.That(load, Does.Contain("fields = null;\n\t\t\tzoneAnchors = null;"), "a mismatch drops every model built at load");
			Assert.That(load, Does.Contain("void RecheckLoadZones(List<CPos> spreadersNow)"), "the zone model's spreaders are re-checked at its own first use");
			Assert.That(planner, Does.Contain("RecheckLoadZones(spreaders);"), "EnsureAnchorModel re-checks before EnsureZoneModel");
			Assert.That(load, Does.Not.Contain("ActorsWithTrait").And.Not.Contain("world.Actors"), "the spreader read stays the one site in ExpansionPlannerBotModule.cs (fog audit count)");

			var expand = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpandFix.cs");
			Assert.That(expand, Does.Contain("SeedAssetIndex();\n\n\t\t\tLoadDefenceCover();\n\t\t\tWarmModelsAtLoad();"));
			Assert.That(Count(planner, "world.ActorsWithTrait<ISeedableResource>()"), Is.EqualTo(1));
			Assert.That(Count(planner, "var spreaders = SpreaderCells();"), Is.EqualTo(1));

			var refDemand = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.RefDemand.cs");
			Assert.That(refDemand, Does.Contain("if (loadModelBuilding)"), "the zone observer row waits for the first use when built at load");

			var ai = Source("packaging/ai.yaml");
			Assert.That(ai, Does.Contain("\t\tPerfFieldProximity: true\n"));
			Assert.That(ai, Does.Contain("PerfLoadModels: true\n"));
		}
	}
}
