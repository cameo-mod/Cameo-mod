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
	// M2-e S1b (M2E_STRICT_ARMING_AUDIT_DESIGN_02 section 3 A): the DEV row writer for squad order sites. Pins only: the writer is DEV-only and the
	// squad manager needs a World to run, so the rows themselves are checked in a DEV game, not here.
	[TestFixture]
	public sealed class SquadOrderSiteWriterS1bTest
	{
		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void TheWriterHasItsOwnFileAndTheSiteRowKind()
		{
			var writer = RepoFile("OpenRA.Mods.Cameo.Dev/SquadOrderSiteWriterDev.cs");
			Assert.That(writer, Does.Contain("cameo-ai-squadorder-{uid}.jsonl"), "its own file, not the player-event stream");
			Assert.That(writer, Does.Contain("sq_order_site"));
			Assert.That(writer, Does.Contain("\\\"seat\\\":\\\"seat_"), "the seat key is the seat index, as the other DEV writers spell it");
		}

		[Test]
		public void TheWriterReadsTheDoorTalliesOnlyAtGameOver()
		{
			var writer = RepoFile("OpenRA.Mods.Cameo.Dev/SquadOrderSiteWriterDev.cs");
			Assert.That(writer, Does.Contain("void IGameOver.GameOver(World world)"));
			Assert.That(writer, Does.Contain("WriteSiteRows(world);"));
			Assert.That(writer, Does.Contain("SquadOrderDoor.DevTakeAndReset()"));
			var disposingAt = writer.IndexOf("void INotifyActorDisposing.Disposing", StringComparison.Ordinal);
			// The Disposing body only: it ends where the WriteSiteRows definition starts (the old slice ran to the end of the file and so always contained that name).
			var disposing = writer[disposingAt..writer.IndexOf("void WriteSiteRows(World world)", disposingAt, StringComparison.Ordinal)];
			Assert.That(disposing, Does.Not.Contain("WriteSiteRows"), "disposal is a hand-off only, as in the sibling DEV writers");
		}

		[Test]
		public void TheWriterWritesNoCounterThatNothingMeasuresYet()
		{
			var writer = RepoFile("OpenRA.Mods.Cameo.Dev/SquadOrderSiteWriterDev.cs");
			foreach (var counter in new[] { "unleased", "dropped", "refused", "preempt" })
				Assert.That(writer, Does.Not.Contain(counter), "no zero is written for " + counter + " before the lease logic exists");
		}

		[Test]
		public void TheDevTraitIsRegisteredInTheDevYamlOnly()
		{
			var yaml = RepoFile("mods/cameo/rules/dev/logging.yaml");
			Assert.That(yaml, Does.Contain("\tSquadOrderSiteWriterDev:\n"));
			Assert.That(yaml, Does.Contain("\tRaidHarvLogWriterDev:\n\tSquadOrderSiteWriterDev:\n"), "listed in the World block, next to its sibling");
		}
	}
}
