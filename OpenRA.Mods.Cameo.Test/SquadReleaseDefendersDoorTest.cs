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
	// M2-e S3b-2b (ReleaseDefenders, the protection release): a unit that moves to another squad (guerrilla, harass, fire support) does so
	// inside one SquadLeaseDoor move, so its lease stands; a unit that goes to the pool leaves with the drain keep. Source pins only.
	[TestFixture]
	public sealed class SquadReleaseDefendersDoorTest
	{
		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		static string Body(string text)
		{
			var start = text.IndexOf("internal void ReleaseDefenders(", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "ReleaseDefenders is in the manager");
			var end = text.IndexOf("protectSq.Units.Clear();", start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "the leftover clear follows the loop");
			return text.Substring(start, end - start);
		}

		[Test]
		public void TransfersAreOneDoorMove()
		{
			var body = Body(RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.cs"));
			var moves = 0;
			for (var i = body.IndexOf("using (SquadLeaseDoor<Actor>.Move(squadLeaseDoor))", StringComparison.Ordinal);
				i >= 0; i = body.IndexOf("using (SquadLeaseDoor<Actor>.Move(squadLeaseDoor))", i + 1, StringComparison.Ordinal))
				moves++;

			Assert.That(moves, Is.EqualTo(3), "guerrilla, harass and fire support each move inside the door");
			Assert.That(body.Split(new[] { "if (SquadRemoveDrainOn())" }, StringSplitOptions.None).Length - 1, Is.EqualTo(3),
				"C1: each transfer is gated by the squad_remove_drain row (off = the single add, as before)");
			Assert.That(body, Does.Contain("RemoveFromSquad(protectSq, u, keepLease: false);\n\t\t\t\t\t\t\tguerrilla.Units.Add(u);"),
				"the guerrilla transfer removes from protectSq before it adds (remove-then-add inside the move)");
			Assert.That(body, Does.Contain("\n\t\t\t\t\telse\n\t\t\t\t\t\tguerrilla.Units.Add(u);"), "row off: the guerrilla add alone");
			Assert.That(body, Does.Contain("RemoveFromSquad(protectSq, u, keepLease: false);\n\t\t\t\t\t\t\tAddToHarassSquad(bot, u);"));
			Assert.That(body, Does.Contain("\n\t\t\t\t\telse\n\t\t\t\t\t\tAddToHarassSquad(bot, u);"), "row off: the harass add alone");
			Assert.That(body, Does.Contain("RemoveFromSquad(protectSq, u, keepLease: false);\n\t\t\t\t\t\t\treleasedFs.Units.Add(u);"));
			Assert.That(body, Does.Contain("\n\t\t\t\t\telse\n\t\t\t\t\t\treleasedFs.Units.Add(u);"), "row off: the fire support add alone");
		}

		[Test]
		public void ThePoolLeavesWithTheDrainKeep()
		{
			var body = Body(RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.cs"));
			var keep = body.IndexOf("RemoveFromSquad(protectSq, u, keepLease: true);", StringComparison.Ordinal);
			var pool = body.IndexOf("unitsHangingAroundTheBase.Add(u);", StringComparison.Ordinal);
			var ledger = body.IndexOf("LedgerToPool(nameof(ReleaseDefenders), \"defender_to_pool\"", StringComparison.Ordinal);
			Assert.That(keep, Is.GreaterThan(pool), "the pool add comes first, then the removal with the keep");
			Assert.That(keep, Is.LessThan(ledger), "the removal is before the pool ledger line (the pin order of the ledger test)");
		}

		[Test]
		public void TheLeftoverClearStaysAfterTheLoop()
		{
			var text = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.cs");
			Assert.That(text, Does.Contain("\t\t\tprotectSq.Units.Clear();\n\t\t\tprotectSq.ProtectAnchor = null;"),
				"units the loop skipped (not orderable) are still cleared, as before");
		}
	}
}
