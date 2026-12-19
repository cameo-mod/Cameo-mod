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
	// M5-d R10 (per-actor tick cost outside the bots; 12-18 playtest sim_agg): source pins of the behaviour-neutral per-tick fixes.
	// Behaviour is covered by the existing runtime tests (SuperweaponPlugLimitRuntimeTest).
	[TestFixture]
	public sealed class M5dR10TickCostTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Body(string src, string start, string end)
		{
			var a = src.IndexOf(start, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), start);
			var b = src.IndexOf(end, a, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), end);
			return src.Substring(a, b - a);
		}

		[Test]
		public void TheSuperweaponSweepSkipsTheWorldWhenNoPlugIsQueued()
		{
			var src = Source("mods/Cameo/Traits/World/SuperweaponPlugLimit.cs");
			var reconcile = Body(src, "void Reconcile(World world)", "// Cash share of a cancelled item's refund");
			Assert.That(reconcile, Does.Contain("if (swScratch.Count == 0)\n\t\t\t\treturn;"), "no SW plug queued: no tech-tree scan, no sort, no allocation");
			Assert.That(reconcile.IndexOf("if (swScratch.Count == 0)", StringComparison.Ordinal),
				Is.LessThan(reconcile.IndexOf("HasPrerequisites(GlobalSwLimit)", StringComparison.Ordinal)), "the early return comes before any HasPrerequisites (a world scan per call)");
			Assert.That(reconcile, Does.Not.Contain("OrderBy("), "one sort of the SW items only, never of every queue per player");
			Assert.That(reconcile, Does.Not.Contain("new[] {"), "no per-tick array allocation");
			Assert.That(reconcile, Does.Contain("swScratch.Clear();"), "the scratch list is bounded: cleared every sweep");
			Assert.That(reconcile.Split("swScratch.Clear();").Length - 1, Is.EqualTo(2), "cleared at the start and at the end of a sweep (Fable N1: no references kept to the next tick)");
		}
	}
}
