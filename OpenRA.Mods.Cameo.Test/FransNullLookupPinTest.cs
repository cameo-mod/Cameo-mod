#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// FRANS-PRUNE-01 (Opus ruling): the prune removed the dormant Frans modules, so a service lookup that used to return the disabled dormant instance
	/// now returns null. Each null path must give exactly the answer the disabled instance gave before. These source pins hold the null handling of the
	/// lookups that are behaviour-neutral (a disabled instance answered the same as null). The ground-commander lookups are NOT pinned here: a disabled
	/// Ground Commander answered from its yaml lists and from the live General's ground anchor, so its null path is an open ruling, not a pin.
	/// </summary>
	[TestFixture]
	public class FransNullLookupPinTest
	{
		const string Frans = "OpenRA.Mods.Fransbot/Traits/";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void TheBaseBuilderNullCountsAsAnUnfinishedOpening()
		{
			// A disabled BaseBuilder kept openingStage at Power1, so OpeningComplete was false and raids stayed suppressed.
			Assert.That(RepoFile(Frans + "FransGeneralBotModule.cs"),
				Does.Contain("var raidsSuppressedByOpening = baseBuilderService == null || !baseBuilderService.OpeningComplete;"));
		}

		[Test]
		public void TheOreEconomyNullMeansNoOreNodeOwnership()
		{
			// A disabled Harvester writes visibleMineCount only from BotTick, so it reported 0 mines: the null path gives the same answer.
			Assert.That(RepoFile(Frans + "FransGeneralBotModule.cs"),
				Does.Contain("var useOreNodeOwnership = oreEconomyService != null && oreEconomyService.VisibleMineCount > 0;"));
		}

		[Test]
		public void TheExpansionStateNullGivesTheEmptyObjectiveLists()
		{
			// A disabled MCV expansion manager had no active pioneer objective and no tracked objectives, so both lists were empty.
			var general = RepoFile(Frans + "FransGeneralBotModule.cs");
			Assert.That(general, Does.Contain("var expansionBlockedObjectives = expansionStateService != null"));
			Assert.That(general, Does.Contain("expansionStateService?.ReconRequiredExpansionObjectives ?? Array.Empty<CPos>()"));
		}

		[Test]
		public void TheCaptureTransportNullIsNotHandlingAPassenger()
		{
			// A disabled transport commander had no missions, so IsHandlingPassenger(id) was false: the null-safe form keeps that answer.
			Assert.That(RepoFile(Frans + "FransCommandBidBotModule.cs"),
				Does.Contain("if (transportService?.IsHandlingPassenger(actorId) == true)"));
		}
	}
}
