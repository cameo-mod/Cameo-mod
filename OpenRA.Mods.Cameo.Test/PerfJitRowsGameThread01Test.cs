#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
#if CAMEO_DEV_LOGGING
using OpenRA.Mods.Cameo.Traits;
#endif

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-JITROWS-GAMETHREAD-01: the BOT-JIT-04 list holds game-thread compiles only, and its last line says what is missing.
	[TestFixture]
	public sealed class PerfJitRowsGameThread01Test
	{
		static string Source() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source",
			"mods/Cameo/Traits/World/BotJitEventsDev.cs")).Replace("\r\n", "\n");

		[Test]
		public void TheFileIsDevOnlyKeepsTheCapAndTheLastLineNamesWhatIsMissing()
		{
			var source = Source();
			Assert.That(source, Does.StartWith("#if CAMEO_DEV_LOGGING\n"));
			Assert.That(source, Does.EndWith("#endif\n"));
			Assert.That(source, Does.Contain("readonly BotJitRowBookDev rows = new(512);"));
			foreach (var field in new[] { "full_drops=", "pair_drops=", "last_row_tick=", "other_count=", "other_ms=", "game_tid=" })
				Assert.That(source.Split(field).Length - 1, Is.EqualTo(1), field);
		}

#if CAMEO_DEV_LOGGING
		[Test]
		public void OnlyTheGameThreadTakesPlacesAndTheOthersAreSummed()
		{
			var book = new BotJitRowBookDev(2);
			book.Add(7, 100, 20000, 9, "T", "Background", 4);
			book.Add(7, 200, 500, 9, "T", "BackgroundShort", 4);
			book.Add(7, 300, 9999, 7, "T", "TooShort", 3);
			book.Add(7, 400, 10000, 7, "T", "Game", 5);
			Assert.That(book.Count, Is.EqualTo(1), "a row needs the game thread and 1 ms");
			Assert.That(book[0].Name, Is.EqualTo("Game"));
			Assert.That(book[0].Us, Is.EqualTo(1000));
			Assert.That((book.OtherCount, book.OtherTime), Is.EqualTo((2, 20500L)), "short background compiles are counted too");

			book.Add(7, 500, 10000, 7, "T", "Second", 5);
			book.Add(7, 600, 10000, 7, "T", "Third", 5);
			Assert.That((book.Count, book.FullDrops), Is.EqualTo((2, 1)), "a full list counts what it loses");
			Assert.That(book[1].Name, Is.EqualTo("Second"));
		}

		[Test]
		public void AnUnknownGameThreadKeepsEveryRowAsBefore()
		{
			var book = new BotJitRowBookDev(4);
			book.Add(0, 100, 20000, 9, "T", "A", 4);
			book.Add(0, 200, 20000, 7, "T", "B", 5);
			Assert.That((book.Count, book.OtherCount), Is.EqualTo((2, 0)));
		}

		[Test]
		public void TheListenerLearnsTheThreadThatMarksTheFirstTick()
		{
			using var listener = new BotJitEventsDev();
			listener.Mark(10);
			Assert.That(listener.GameThread, Is.Zero, "nothing starts in the first ten ticks");
			listener.Mark(11);
			var here = listener.GameThread;
			Assert.That(here, Is.Not.Zero);

			long there = 0;
			var thread = new System.Threading.Thread(() =>
			{
				using var other = new BotJitEventsDev();
				other.Mark(11);
				there = other.GameThread;
			});
			thread.Start();
			thread.Join();
			Assert.That(there, Is.Not.Zero.And.Not.EqualTo(here));
			Assert.That(listener.GameThread, Is.EqualTo(here), "a second listener does not change the first");
		}
#endif
	}
}
