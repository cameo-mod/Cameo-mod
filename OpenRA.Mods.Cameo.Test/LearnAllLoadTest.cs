#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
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
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// LEARN-ALL load time (Orchestrator, USER rule 11-30: one-time work at load, no lag after tick 10): the accepted snapshot is read ONCE in Created and held in memory.
	// No decision, refresh or seat read opens a file. LearnAllBotModule cannot be constructed without a world, so these are source pins in the style of the other LearnAll tests;
	// the pure resolver is covered by LearnAllSnapshotTest and LearnAllCoreTest.
	[TestFixture]
	public sealed class LearnAllLoadTest
	{
		const string ModulePath = "mods/Cameo/Traits/BotModules/LearnAll/LearnAllBotModule.cs";
		const string LoadStart = "\t\tLearnTable Load()\n";
		const string LoadEnd = "public string LoadStatus { get; private set; } = \"\";";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string WithoutLoad(string module)
		{
			var start = module.IndexOf(LoadStart, StringComparison.Ordinal);
			var end = module.IndexOf(LoadEnd, start, StringComparison.Ordinal) + LoadEnd.Length;
			Assert.That(start, Is.GreaterThan(0), "Load() is present");
			Assert.That(end, Is.GreaterThan(start), "LoadStatus follows Load()");
			return module.Remove(start, end - start);
		}

		[Test]
		public void TheSnapshotIsLoadedOnceInCreatedAndNotOnTheFirstDecision()
		{
			var module = Source(ModulePath);

			Assert.That(module, Does.Contain("protected override void Created(Actor self)\n\t\t{\n\t\t\tbase.Created(self);\n\t\t\ttable = Load();\n\t\t}"));
			Assert.That(module, Does.Not.Contain("??= Load()"), "no lazy first-decision load");
			Assert.That(module.Split("Load()").Length - 1, Is.EqualTo(2), "Load() is declared once and called once (in Created)");
			Assert.That(module, Does.Contain("LearnTable table = new();"), "an empty table is the neutral initial value");
		}

		[Test]
		public void NoLearnAllCallOpensAFileAfterCreated()
		{
			var module = Source(ModulePath);
			var rest = WithoutLoad(module);

			foreach (var banned in new[] { ".Open(", ".Exists(", "ModData", "DefaultFileSystem", "FileSystem", "File.", "System.IO", "Stream", "LearnedFilePath", "MiniYaml.From" })
				Assert.That(rest, Does.Not.Contain(banned), "outside Load() the module must not touch a file: " + banned);

			var load = module.Substring(module.IndexOf(LoadStart, StringComparison.Ordinal));
			Assert.That(load.Split(".Open(").Length - 1, Is.EqualTo(1), "one open of the snapshot file");
			Assert.That(load.Split("DefaultFileSystem").Length - 1, Is.EqualTo(1));
		}

		[Test]
		public void AMissingOrBrokenSnapshotLoadsTheEmptyTableAndNeverAbortsTheWorldLoad()
		{
			var module = Source(ModulePath);
			var load = module.Substring(module.IndexOf(LoadStart, StringComparison.Ordinal));
			load = load.Substring(0, load.IndexOf(LoadEnd, StringComparison.Ordinal));

			Assert.That(load, Does.Contain("if (!fs.Exists(path))\n\t\t\t{\n\t\t\t\tLoadStatus = \"missing\";\n\t\t\t\treturn new LearnTable();\n\t\t\t}"), "missing file = empty table");
			Assert.That(load, Does.Contain("catch (Exception)\n\t\t\t{\n\t\t\t\tLoadStatus = \"error\";\n\t\t\t\treturn new LearnTable();\n\t\t\t}"), "open or parse failure = empty table (fail closed), no throw out of Created");
			Assert.That(load, Does.Contain("LearnAllSnapshot.Parse(MiniYaml.FromStream(stream, Info.LearnedFile))"), "the parse is still LearnAllSnapshot.Parse (unknown version = empty table)");

			// the parse policy itself, on text (no file): unknown version and empty input give the empty table
			Assert.That(LearnAllSnapshot.ParseText("").Find("any", "k"), Is.Null);
			Assert.That(LearnAllSnapshot.ParseText("BotLearnAll:\n\tVersion: 999\n\tKnob@any__k:\n\t\tGlobal: 1200\n").Find("any", "k"), Is.Null, "another version = empty table");
			Assert.That(LearnAllSnapshot.ParseText("BotLearnAll:\n\tVersion: 1\n\tKnob@any__k:\n\t\tGlobal: 1200\n").Find("any", "k"), Is.Not.Null, "control: the current version is read");
		}
	}
}
