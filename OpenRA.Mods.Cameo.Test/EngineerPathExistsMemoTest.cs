#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-UB-ENG-02 equivalence pin: the Engineer's existence answer is reused within one world tick and
	// recomputed on the next. Both answers (true and NoPath) are kept. Keys are independent.
	[TestFixture]
	public class EngineerPathExistsMemoTest
	{
		static string Source(string file) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string part)
		{
			var n = 0;
			for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal))
				n++;
			return n;
		}

		[Test]
		public void AnswerIsRememberedWithinTheTick()
		{
			var memo = new EngineerPathExistsMemo<string>();
			var from = new CPos(10, 10);
			var to = new CPos(40, 12);

			Assert.That(memo.TryGet(5, "wheeled", from, to, out _), Is.False, "nothing is known before the first store");
			memo.Store(5, "wheeled", from, to, true);
			Assert.That(memo.TryGet(5, "wheeled", from, to, out var exists), Is.True);
			Assert.That(exists, Is.True, "the stored answer is returned for the same tick");
		}

		[Test]
		public void NoPathIsRememberedToo()
		{
			var memo = new EngineerPathExistsMemo<string>();
			var from = new CPos(10, 10);
			var to = new CPos(40, 12);

			memo.Store(5, "wheeled", from, to, false);
			Assert.That(memo.TryGet(5, "wheeled", from, to, out var exists), Is.True, "a NoPath answer is a known answer");
			Assert.That(exists, Is.False, "NoPath is kept as NoPath");
		}

		[Test]
		public void TickChangeRecomputes()
		{
			var memo = new EngineerPathExistsMemo<string>();
			var from = new CPos(10, 10);
			var to = new CPos(40, 12);

			memo.Store(5, "wheeled", from, to, true);
			Assert.That(memo.TryGet(6, "wheeled", from, to, out _), Is.False, "a new tick clears the table");
			Assert.That(memo.Count, Is.EqualTo(0));
		}

		[Test]
		public void KeysAreIndependent()
		{
			var memo = new EngineerPathExistsMemo<string>();
			var a = new CPos(10, 10);
			var b = new CPos(40, 12);
			var c = new CPos(41, 12);

			memo.Store(5, "wheeled", a, b, true);
			Assert.That(memo.TryGet(5, "tracked", a, b, out _), Is.False, "another locomotor is another answer");
			Assert.That(memo.TryGet(5, "wheeled", b, a, out _), Is.False, "the direction matters: source and target are not swapped");
			Assert.That(memo.TryGet(5, "wheeled", a, c, out _), Is.False, "another target is another answer");
		}

		[Test]
		public void EngineerUsesTheCachedExistenceAndOneEngineScanPerPair()
		{
			var body = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");

			Assert.That(body, Does.Contain("if (mobile == null || !PathExistsCached(mobile, capturer.Location, target.Location))"),
				"SafeRoute asks the cached answer");
			Assert.That(Count(body, "PathExistsForLocomotor(mobile.Locomotor, from, to)"), Is.EqualTo(1),
				"the engine scan lives in PathExistsCached only");
			Assert.That(Count(body, "PathExistsForLocomotor(mobile.Locomotor, capturer.Location, target.Location)"), Is.EqualTo(0),
				"SafeRoute no longer scans the terrain directly");
		}

		[Test]
		public void MemoRollsWithTheWorldTick()
		{
			var body = Source("mods/Cameo/Traits/BotModules/EngineerPathExistsMemo.cs");

			Assert.That(body, Does.Contain("if (now == tick)"), "the table is rolled on a tick change, the same rule as EngineerRouteMemo");
		}
	}
}
