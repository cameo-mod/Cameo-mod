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
	// ALLOC-BOT-REUSE-01 site 1: the annulus scan keeps its working memory, but no answer of an earlier scan and no shared result.
	[TestFixture]
	public sealed class AllocAdvisorScan01Test
	{
		static string Source(string file) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/CA/Traits/BotModules/BotModuleLogic", file)).Replace("\r\n", "\n");

		static string Scan()
		{
			var source = Source("BaseBuilderQueueManagerCA.cs");
			var from = source.IndexOf("\t\tList<CPos> BuildAdvisorLegalCells(", StringComparison.Ordinal);
			var to = source.IndexOf("// TEAM-DEFEND-02", from, StringComparison.Ordinal);
			Assert.That(from, Is.GreaterThan(0));
			Assert.That(to, Is.GreaterThan(from));
			return source[from..to];
		}

		[TestCase("providers", "advisorProviders", "providers.TryGetValue(")]
		[TestCase("ring", "advisorRing", "ring.Add(")]
		[TestCase("gapBlocks", "advisorGapBlocks", "gapBlocks.TryGetValue(")]
		public void EveryScanClearsTheKeptMemoryBeforeItsFirstUse(string local, string field, string use)
		{
			var scan = Scan();
			var clear = scan.IndexOf($"var {local} = {field};\n\t\t\t{local}.Clear();", StringComparison.Ordinal);
			Assert.That(clear, Is.GreaterThan(0));
			Assert.That(scan.IndexOf(use, StringComparison.Ordinal), Is.GreaterThan(clear));
		}

		[Test]
		public void TheReturnedListIsNewAndTheMemoryHasOneUser()
		{
			var scan = Scan();
			Assert.That(scan, Does.Contain("var legal = new List<CPos>();"));
			Assert.That(scan, Does.Contain("return legal;"));
			var source = Source("BaseBuilderQueueManagerCA.cs");
			foreach (var field in new[] { "advisorProviders", "advisorRing", "advisorGapBlocks" })
				Assert.That(source.Split(field).Length - 1, Is.EqualTo(2), field + ": the field and its one reader");
		}
	}
}
