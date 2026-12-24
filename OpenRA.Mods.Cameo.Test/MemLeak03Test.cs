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
	// MEM-LEAK-03 (MEM_GROWTH_RCA_01 item 3; Orchestrator rule 12-18: every collection bounded or pruned). Source pins.
	[TestFixture]
	public sealed class MemLeak03Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheCombatVetoCachesDropExpiredEntries()
		{
			var src = Source("mods/Cameo/Traits/BotModules/CombatVetoBotModule.cs");
			Assert.That(src, Does.Contain("if (IsTraitDisabled)\n\t\t\t\treturn false;\n\n\t\t\tPruneExpired();\n\t\t\tvar key = (squad, \"engage\");"));
			Assert.That(src, Does.Contain("if (IsTraitDisabled)\n\t\t\t\treturn false;\n\n\t\t\tPruneExpired();\n\t\t\tvar key = (squad, \"flee\");"));
			Assert.That(src, Does.Contain("if (now - kv.Value.Tick >= Info.VetoCacheTicks)"), "an expired verdict is recomputed anyway: dropping it is neutral");
			Assert.That(src, Does.Contain("if (now - kv.Value >= Info.VetoCardTicks)"), "an expired card acts as absent anyway");
			Assert.That(src, Does.Contain("nextPruneTick = now + System.Math.Max(1, Info.VetoCacheTicks);"), "at most one prune per cache window");
		}

		[Test]
		public void TheMenuWorldIsSampledWithinBounds()
		{
			var src = Source("mods/Cameo.Dev/AiMemoryTelemetryDev.cs");
			Assert.That(src, Does.Contain("var menu = world.Type == WorldType.Shellmap;"));
			Assert.That(src, Does.Contain("if (menuWorlds >= MenuWorldFileCap)\n\t\t\t\t\treturn;"), "menu files per process are capped");
			Assert.That(src, Does.Contain("new AiQueuedJsonlWriter($\"cameo-ai-memory-menu-{key}.jsonl\", \"memory\", MenuByteCap, MenuRecordCap)"), "each menu file is row- and byte-capped");
			Assert.That(src, Does.Contain("if (!AiMatchLogWriter.Eligible(world.Type, world.IsReplay, world.IsLoadingGameSave, Game.IsHost))\n\t\t\t\t\treturn;"), "games keep the old gate");
			Assert.That(src, Does.Contain("AiMatchLogWriter.AppendString(b, \"world_kind\", worldKind);"));
			Assert.That(src, Does.Contain("if (!writer.TryWrite(b.ToString()))\n\t\t\t{\n\t\t\t\tended = true;"), "a capped file stops building rows (Fable N2)");
		}

		[Test]
		public void TheWorldRingIsWeakAndFixed()
		{
			var src = Source("mods/Cameo.Dev/AiMemoryTelemetryDev.cs");
			Assert.That(src, Does.Contain("public readonly WeakReference<World> World;"), "the metadata ring holds only a weak world reference");
			Assert.That(src, Does.Contain("static readonly WorldRingEntry[] WorldRing = new WorldRingEntry[WorldRingSize];"), "fixed metadata ring, overwritten in order");
			Assert.That(src, Does.Contain("worldRingNext = (worldRingNext + 1) % WorldRingSize;"), "fixed ring, overwritten in order");
			Assert.That(src, Does.Contain("if (!w.Disposing)\n\t\t\t\t\tcontinue;\n\n\t\t\t\tworldsDisposedAlive++;"));
		}

		[Test]
		public void MenuKeysAreUniquePerProcessAndSequence()
		{
			// The test project does not reference the DEV assembly, so this is a source pin.
			var src = Source("mods/Cameo.Dev/AiMemoryTelemetryDev.cs");
			Assert.That(src, Does.Contain("uid = MenuUid(process.Id, process.StartTime.ToUniversalTime().Ticks, ++menuWorlds);"), "pid + start time + sequence: an exclusive create never collides");
		}
	}
}
