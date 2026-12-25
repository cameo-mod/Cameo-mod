#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// MASTERAI-COST-02: the rebuild over several bot visits.
	[TestFixture]
	public sealed class MasterAiCost02Test
	{
		[TestCase(false, 25, 12, 1)]
		[TestCase(true, 25, 0, 3)]
		[TestCase(true, 25, 1, 3)]
		[TestCase(true, 25, 12, 3)]
		[TestCase(true, 25, 13, 2)]
		[TestCase(true, 25, 25, 2)]
		[TestCase(true, 25, 26, 1)]
		[TestCase(true, 0, 12, 1)]
		public void ThePublishIsNeverLaterThanAllowed(bool split, int maxDelay, int visitTicks, int visits)
		{
			Assert.That(MasterAiBotModule.RebuildVisits(split, maxDelay, visitTicks), Is.EqualTo(visits));
			Assert.That((visits - 1) * visitTicks, Is.LessThanOrEqualTo(maxDelay));
		}

		[TestCase(100, false)]
		[TestCase(124, false)]
		[TestCase(125, false)]
		[TestCase(126, true)]
		public void AnOldRebuildIsNotResumed(int tick, bool expired)
		{
			Assert.That(MasterAiBotModule.RebuildExpired(tick, 100, 25), Is.EqualTo(expired));
		}

		static string Source(string path, [System.Runtime.CompilerServices.CallerFilePath] string testPath = "") =>
			File.ReadAllText(Path.Combine(Path.GetDirectoryName(testPath), "..", path)).Replace("\r\n", "\n");

		[Test]
		public void EveryCutDropsTheGoneActorsAndTheEnemyPassTakesItsOwnTick()
		{
			var module = Source("OpenRA.Mods.Cameo/Traits/BotModules/BotSituation.cs");
			Assert.That(module.Split("yield return true;").Length - 1, Is.EqualTo(2), "two cuts");
			Assert.That(module, Does.Contain("yield return true;\n\t\t\t\ttick = player.World.WorldTick;\n\t\t\t\townBuildings = DropGone(ownBuildings);"));
			Assert.That(module, Does.Contain("yield return true;\n\t\t\t\townBuildings = DropGone(ownBuildings);"), "the second cut keeps the tick of the enemy pass");
			Assert.That(module.IndexOf("currentUrgency = urgency;", StringComparison.Ordinal),
				Is.LessThan(module.IndexOf("if (visits >= 2)", StringComparison.Ordinal)), "the threats and the urgency run in the visit of the enemy pass");
			Assert.That(module, Does.Contain("if (rebuildParts != null)"), "no second rebuild while one is under way");
			Assert.That(Source("OpenRA.Mods.Cameo/Traits/BotModules/BotActorBuckets.cs"), Does.Contain("live.RemoveAll(static a => a.IsDead || !a.IsInWorld);"));
			Assert.That(module, Does.Contain("protected override void TraitDisabled(Actor self)\n\t\t{\n\t\t\tDropRebuild();"), "a disabled module keeps no rebuild");
			Assert.That(module.Split("s.Tick > prevSnapshotTick && s.Tick <= tick").Length - 1, Is.EqualTo(2), "a sample newer than the published tick counts in the next publish only");
		}

		[Test]
		public void TheRowIsItsOwnNeutralSwitch()
		{
			var switches = Source("tools/ai/increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  masterai_cost_02: neutral"));
			Assert.That(switches, Does.Contain("\n    MasterAiBotModule:\n      SplitRebuild: true\n"));
			Assert.That(Source("mods/cameo/ai/ai.yaml"), Does.Contain("\n\t\tSplitRebuild: true\n"));

			var module = Source("OpenRA.Mods.Cameo/Traits/BotModules/BotSituation.cs");
			Assert.That(module, Does.Contain("public readonly bool SplitRebuild = false;"));
			Assert.That(module, Does.Contain("public readonly int SplitRebuildMaxDelayTicks = 25;"));
		}
	}
}
