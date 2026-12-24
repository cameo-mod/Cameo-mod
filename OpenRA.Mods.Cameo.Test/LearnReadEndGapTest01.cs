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
	// LEARN-READ-END-GAP-01 successor pins. LearnReadProofL3Test and LearnAllExposureTest are not edited; their pins still hold.
	// Both DEV writers take the bot seats once at load (WinState is undefined then) and the end phase never re-tests Spectating,
	// which is true for any player with a decided WinState.
	[TestFixture]
	public sealed class LearnReadEndGapTest01
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Between(string text, string start, string end)
		{
			var from = text.IndexOf(start, StringComparison.Ordinal);
			Assert.That(from, Is.GreaterThanOrEqualTo(0), start);
			var to = text.IndexOf(end, from, StringComparison.Ordinal);
			Assert.That(to, Is.GreaterThan(from), end);
			return text.Substring(from, to - from);
		}

		[Test]
		public void ProofWriterEndPhaseReadsTheLoadTimeSeats()
		{
			var writer = Source("mods/Cameo.Dev/LearnReadProofWriterDev.cs");
			Assert.That(writer, Does.Contain("readonly List<BotSeat> botSeats"));

			var capture = Between(writer, "void CaptureBotSeats(World world)", "void WritePhase(World world, string phase)");
			Assert.That(capture, Does.Contain("p.IsBot && !p.NonCombatant && !p.Spectating"), "the load-time predicate");

			var load = writer.IndexOf("CaptureBotSeats(world);", StringComparison.Ordinal);
			Assert.That(load, Is.GreaterThan(0), "seats are captured at load");
			Assert.That(load, Is.LessThan(writer.IndexOf("WritePhase(world, \"load\")", StringComparison.Ordinal)), "before the load phase");

			var phases = Between(writer, "void WritePhase(World world, string phase)", "string SeatRow(");
			Assert.That(phases, Does.Contain("foreach (var entry in botSeats)"));
			Assert.That(phases, Does.Not.Contain("Spectating"), "the end phase never re-tests Spectating");

			var begin = writer.IndexOf("writer.BeginTerminal(world.WorldTick);", StringComparison.Ordinal);
			var end = writer.IndexOf("WritePhase(world, \"end\");", StringComparison.Ordinal);
			var close = writer.IndexOf("writer.EndTerminal(world.WorldTick);", StringComparison.Ordinal);
			Assert.That(begin, Is.GreaterThan(0));
			Assert.That(begin, Is.LessThan(end), "end rows are written after BeginTerminal");
			Assert.That(end, Is.LessThan(close), "and before EndTerminal");
		}

		[Test]
		public void ExposureWriterGameOverReadsTheLoadTimeSeats()
		{
			var writer = Source("mods/Cameo.Dev/LearnAllExposureWriterDev.cs");
			Assert.That(writer, Does.Contain("readonly List<int> botSeats"));

			var load = Between(writer, "void IWorldLoaded.WorldLoaded(", "void ITick.Tick(");
			Assert.That(load, Does.Contain("if (IsBotSeat(world.Players[i]))").And.Contain("botSeats.Add(i);"), "seats captured at load");

			var gameOver = Between(writer, "void IGameOver.GameOver(World world)", "// The map vector");
			Assert.That(gameOver, Does.Contain("foreach (var i in botSeats)"));
			Assert.That(gameOver, Does.Not.Contain("IsBotSeat(").And.Not.Contain("Spectating"), "GameOver never re-tests the seat");
		}
	}
}
