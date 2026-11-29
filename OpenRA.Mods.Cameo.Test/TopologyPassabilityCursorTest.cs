#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// TACMAP-SPIKE-01 S1 equivalence pin: the resumable passability fill gives the same layer as one synchronous pass, for every
	// slice size, and the switch is off in code, armed only in the generic bot block, with its own row.
	[TestFixture]
	public sealed class TopologyPassabilityCursorTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static List<CPos> Grid(int w, int h)
		{
			var cells = new List<CPos>();
			for (var y = 0; y < h; y++)
				for (var x = 0; x < w; x++)
					cells.Add(new CPos(x, y));
			return cells;
		}

		// A deterministic, non-trivial passability: blocks a sparse diagonal pattern.
		static bool Passable(CPos c) => (c.X * 7 + c.Y * 3) % 5 != 0;

		static Dictionary<CPos, bool> RunInSlices(List<CPos> cells, int unit)
		{
			var layer = new Dictionary<CPos, bool>();
			var cursor = new TopologyPassabilityCursor(cells, Passable);
			while (!cursor.Done)
				cursor.Step(unit, (c, p) => layer[c] = p);
			return layer;
		}

		[Test]
		public void EverySliceSizeGivesTheSameLayerAsOneSynchronousPass()
		{
			var cells = Grid(23, 17);
			var direct = cells.ToDictionary(c => c, Passable);
			foreach (var unit in new[] { 1, 2, 7, 4096, cells.Count, cells.Count * 3 })
			{
				var sliced = RunInSlices(cells, unit);
				Assert.That(sliced.Count, Is.EqualTo(direct.Count), "unit " + unit);
				foreach (var kv in direct)
					Assert.That(sliced[kv.Key], Is.EqualTo(kv.Value), "unit " + unit + " cell " + kv.Key);
			}
		}

		[Test]
		public void EachStepIsBoundedAndTheVisitOrderIsTheCellOrder()
		{
			var cells = Grid(10, 10);
			var cursor = new TopologyPassabilityCursor(cells, Passable);
			var order = new List<CPos>();
			var steps = new List<int>();
			while (!cursor.Done)
				steps.Add(cursor.Step(13, (c, _) => order.Add(c)));

			Assert.That(steps.All(s => s <= 13), Is.True, "no step exceeds the unit");
			Assert.That(steps.Take(steps.Count - 2).All(s => s == 13), Is.True, "every step before the partial one is full; the last step reads nothing and closes the fill");
			Assert.That(order, Is.EqualTo(cells), "visited in the caller's order, exactly once");
			Assert.That(cursor.Step(13, (_, __) => { }), Is.Zero, "a finished cursor does nothing");
		}

		[Test]
		public void AnEmptyListIsDoneAtOnce()
		{
			var empty = new TopologyPassabilityCursor(new List<CPos>(), Passable);
				Assert.That(empty.Step(4, (_, __) => { }), Is.Zero);
				Assert.That(empty.Done, Is.True);
		}

		[Test]
		public void TheSwitchIsOffInCodeAndItsRowIsAnAblationRow()
		{
			Assert.That(new TacticalMapBotModuleInfo().SpreadBuild, Is.False);
			Assert.That(new TacticalMapBotModuleInfo().SpreadCellsPerTick, Is.EqualTo(4096));
			Assert.That(OpenRA.Mods.CA.Traits.AblationIds.TacticalMapSpreadBuild, Is.EqualTo("tm_spread_build"));
		}

		[Test]
		public void TheSpreadFillRunsInsideTheSharedBuildSoOnlyOneSeatBuildsPerKey()
		{
			var src = Source("mods/Cameo/Traits/BotModules/TacticalMapBotModule.cs");
			Assert.That(src, Does.Contain("bool SpreadHeldByOtherSeat()"));
			Assert.That(src, Does.Contain("owner != this && !owner.IsTraitDisabled"));
			Assert.That(src, Does.Contain("if (Info.SpreadBuild && spreadFill == null && SpreadHeldByOtherSeat())") .Or.Contain("if (SpreadOn && spreadFill == null && SpreadHeldByOtherSeat())"));
		}

		[Test]
		public void TheSynchronousFillIsSkippedOnlyWhenTheSpreadAlreadyFilledThePassability()
		{
			var src = Source("mods/Cameo/Traits/BotModules/TacticalMapBotModule.cs");
			Assert.That(src, Does.Contain("if (!passabilityPrefilled)"));
			Assert.That(src, Does.Contain("passability = new CellLayer<bool>(world.Map);"));
		}

		[Test]
		public void TheSwitchIsArmedOnlyInTheGenericBotBlock()
		{
			var lines = Source("packaging/ai.yaml").Split('\n');
			var header = Array.FindIndex(lines, l => l.Trim() == "TacticalMapBotModule:");
			Assert.That(header, Is.GreaterThanOrEqualTo(0));
			var block = lines.Skip(header + 1).TakeWhile(l => !l.StartsWith("\t") || l.StartsWith("\t\t")).ToArray();
			Assert.That(block.Any(l => l.Trim() == "SpreadBuild: True"), Is.True, "armed in the generic block");
			Assert.That(block.Any(l => l.Trim() == "RequiresCondition: genericbot"), Is.True, "and gated to generic bots");
		}
	}
}
