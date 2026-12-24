// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class BuildForward01Test
	{
		[TestCase(0, 0, 4, 90, 1, 1, 0, -20, true)]
		[TestCase(0, 4, 1, -1, 1, 1, 0, 1, false)]
		[TestCase(0, 4, 1, 1, 1, 9, 2, 80, true)]
		[TestCase(0, 5, 0, 2, 0, 4, 2, 90, true)]
		[TestCase(0, 5, 2, 2, 0, 5, 1, 90, true)]
		public void Order(int f, int a, int gap, int gain, int g, int b, int space, int progress, bool wins)
		{
			Assert.That(BuildForwardCA.Score(f, a, gap, gain).CompareTo(BuildForwardCA.Score(g, b, space, progress)) > 0, Is.EqualTo(wins));
		}

		[TestCase(114, false)]
		[TestCase(115, true)]
		[TestCase(116, true)]
		public void ReadyDeadline(int now, bool expired) =>
			Assert.That(BuildForwardCA.Deadline(now, 100), Is.EqualTo(expired));

		[Test]
		public void SidewaysAreaDoesNotCount()
		{
			var goal = new CrawlGoalCA(new CPos(18, 0), 324, "field");
			Assert.That(BuildForwardCA.Toward(new CPos(6, 0), goal), Is.True);
			Assert.That(BuildForwardCA.Toward(new CPos(1, 8), goal), Is.False);
			Assert.That(BuildForwardCA.Score(0, 66, 2, 96).CompareTo(BuildForwardCA.Score(0, 50, 2, 13)), Is.Positive);
		}

		[Test]
		public void SharedVisitAndSwitch()
		{
			static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");
			Assert.That(new BaseBuilderBotModuleCAInfo().BuildForward, Is.False);
			var ai = Source("packaging/ai.yaml");
			var index = ai.IndexOf("\t\tBuildForward: true\n", StringComparison.Ordinal);
			Assert.That(index, Is.GreaterThan(ai.IndexOf("BaseBuilderBotModuleCA@generic:", StringComparison.Ordinal)));
			Assert.That(index, Is.LessThan(ai.IndexOf("BaseBuilderBotModuleCA@classic:", StringComparison.Ordinal)));
			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml"));
			Assert.That(switches, Does.Contain("build_forward_01: restraint"));
			var visit = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.CrawlHold01.cs");
			Assert.That(visit, Does.Contain("if (TryBuildForward(bot, queue, item, actor, orderString, out active))"));
		}

		[TestCase(749, 100, false, true)]
		[TestCase(750, 100, false, false)]
		[TestCase(300, 101, false, false)]
		[TestCase(300, 90, true, false)]
		public void Relief(int now, int excess, bool needsPower, bool held)
		{
			Assert.That(BuildForwardCA.Hold(now, 750, excess, 100, needsPower), Is.EqualTo(held));
		}
	}
}
