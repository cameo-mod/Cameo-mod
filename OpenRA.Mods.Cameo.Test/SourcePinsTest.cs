/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
// TESTPIN-01: pins for SourcePins, the helper that makes source-pinned tests read the repo's own source.
using System;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class SourcePinsTest
	{
		[Test]
		public void PinnedSourceResolvesInsideThisRepositoryNotTheSharedBuildCopy()
		{
			var path = SourcePins.Resolve("mods", "Cameo", "Traits", "BotModules", "ExpansionPlannerBotModule.cs");
			Assert.That(path.StartsWith(SourcePins.Repo(), StringComparison.OrdinalIgnoreCase), Is.True, path);
			Assert.That(path.Contains(Path.Combine("bin", "source")), Is.False, path);
			Assert.That(File.ReadAllText(path), Does.Contain("class ExpansionPlannerBotModule"));
		}

		[Test]
		public void DirectoryPinsEnumerateTheRepoFilesOfTheMappedTree()
		{
			var files = SourcePins.Files("mods/CA/Traits/BotModules", "UnitBuilderBotModuleCA*.cs", false);
			Assert.That(files, Is.Not.Empty);
			Assert.That(files.All(f => f.StartsWith(SourcePins.Repo(), StringComparison.OrdinalIgnoreCase)), Is.True);
			Assert.That(files.All(f => Path.GetFileName(f).StartsWith("UnitBuilderBotModuleCA", StringComparison.Ordinal)), Is.True);
		}

		[Test]
		public void AnUnmappedPinnedPathFailsLoudlyInsteadOfFallingBackToTheBuildCopy()
		{
			Assert.That(() => SourcePins.Resolve("mods", "Cameo", "Traits", "NoSuchPinnedFile.cs"),
				Throws.TypeOf<FileNotFoundException>());
		}
	}
}
