#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// ALLOC-BOT-REUSE-01 site 3: the planner refills its lists at every queue visit.
	[TestFixture]
	public sealed class AllocPlannedQueue01Test
	{
		static string Source(string file) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/CA/Traits/BotModules/BotModuleLogic", file)).Replace("\r\n", "\n");

		[Test]
		public void EveryVisitRefillsTheListsBeforeTheyAreRead()
		{
			var p = Source("BaseBuilderQueueManagerCA.Pipeline01.cs");
			Assert.That(p, Does.Contain("var buildable = pipelineBuildable;\n\t\t\tbuildable.Clear();\n\t\t\tbuildable.AddRange(queue.BuildableItems());\n\t\t\tbuildable.RemoveAll("));
			var fill = p.IndexOf("pipelineBuildableNames.Clear();\n\t\t\tforeach (var a in buildable)\n\t\t\t\tpipelineBuildableNames.Add(a.Name);", StringComparison.Ordinal);
			Assert.That(fill, Is.GreaterThan(0));
			Assert.That(p.IndexOf("Buildable = pipelineBuildableNames,", StringComparison.Ordinal), Is.GreaterThan(fill));
		}

		[Test]
		public void TheKeptListsHaveOneUserEach()
		{
			var p = Source("BaseBuilderQueueManagerCA.Pipeline01.cs");
			Assert.That(p.Split("pipelineBuildable;").Length - 1, Is.EqualTo(1), "only TickQueuePlanned takes the list");
			Assert.That(p.Split("PipelineSnapshot(queue, buildable, power, law)").Length - 1, Is.EqualTo(1), "one snapshot per visit");
			Assert.That(p.Split("pipelineAirRole ??= ").Length - 1, Is.EqualTo(1));
		}
	}
}
