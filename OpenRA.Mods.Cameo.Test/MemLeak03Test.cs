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
	}
}
