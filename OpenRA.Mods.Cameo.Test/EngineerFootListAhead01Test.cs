#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// ENGINEER-FOOT-LIST-AHEAD-01 (row engineer_foot_list_ahead_01): the judged target list is rebuilt shortly before the capture visit that
	// would find it too old, in a tick of its own. The rule is pure (EngineerFootListAhead); source pins prove that no visit is moved.
	[TestFixture]
	public sealed class EngineerFootListAhead01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void OnlyAListThatWouldBeTooOldAtTheVisitIsRebuiltAndOnlyShortlyBefore()
		{
			// Visit due at 1000, list limit 250, window 25.
			Assert.That(EngineerFootListAhead.Due(974, 1000, 25, 700, 250), Is.False, "26 ticks before: not yet");
			Assert.That(EngineerFootListAhead.Due(975, 1000, 25, 700, 250), Is.True, "25 ticks before, age 300 at the visit");
			Assert.That(EngineerFootListAhead.Due(999, 1000, 25, 700, 250), Is.True);
			Assert.That(EngineerFootListAhead.Due(1000, 1000, 25, 700, 250), Is.False, "the due visit rebuilds as before");
			Assert.That(EngineerFootListAhead.Due(1001, 1000, 25, 700, 250), Is.False);
			Assert.That(EngineerFootListAhead.Due(990, 1000, 25, 750, 250), Is.False, "age 250 at the visit is still fresh");
			Assert.That(EngineerFootListAhead.Due(990, 1000, 25, 749, 250), Is.True);
			Assert.That(EngineerFootListAhead.Due(990, 1000, 25, -1, 250), Is.True, "never built");
			Assert.That(EngineerFootListAhead.Due(990, 1000, 0, 700, 250), Is.False, "window 0 = off");
		}

		[Test]
		public void AfterARebuildTheSameWindowDoesNotRebuildAgainAndTheVisitReusesTheList()
		{
			// Rebuilt at 975 for the visit at 1000: fresh there and at the next visit (1125), too old at 1250, so the next rebuild is at 1225.
			Assert.That(EngineerFootListAhead.Due(976, 1000, 25, 975, 250), Is.False);
			Assert.That(EngineerFootCandidates.Fresh(1000, 975, 250), Is.True);
			Assert.That(EngineerFootListAhead.Due(1100, 1125, 25, 975, 250), Is.False);
			Assert.That(EngineerFootCandidates.Fresh(1125, 975, 250), Is.True);
			Assert.That(EngineerFootListAhead.Due(1224, 1250, 25, 975, 250), Is.False);
			Assert.That(EngineerFootListAhead.Due(1225, 1250, 25, 975, 250), Is.True);
		}

		[Test]
		public void NoVisitIsMovedAndTheWalkIsTheVisitsOwn()
		{
			var engineer = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");
			Assert.That(engineer, Does.Contain("\t\t\tFootListAhead(visitTick);\n\n\t\t\tif (captureTicks.TryFire(BotVisitClock.Of(bot)))\n"));
			Assert.That(engineer.Split("FootListAhead(").Length - 1, Is.EqualTo(1));
			Assert.That(engineer.Split("captureTicks.TryFire(").Length - 1, Is.EqualTo(1));

			var row = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.FootListAhead01.cs");
			Assert.That(row, Does.Contain("public readonly bool FootListAhead = false;"));
			Assert.That(row, Does.Contain("public readonly int FootListAheadTicks = 25;"));
			Assert.That(row, Does.Contain("if (!Info.FootListAhead || !FootCandidateCostOn || capturingTypes.Count == 0 ||"));
			Assert.That(row, Does.Contain("EngineerFootListAhead.Due(visitTick, captureTicks.Due, Info.FootListAheadTicks, footJudgedTick, Info.FootCandidateTicks)"));
			Assert.That(row, Does.Contain("!assigned.ContainsKey(a)"), "no capturer without a job: no walk");
			Assert.That(row, Does.Contain("footJudgedTick = -1;\n\t\t\tFootJudgedOf(null);"));

			// The period is only read: nothing here fires it or moves its deadline.
			Assert.That(row, Does.Not.Contain("TryFire"));
			Assert.That(row, Does.Not.Contain("captureTicks.Due ="));
			Assert.That(row, Does.Not.Contain("captureTicks ="));
		}
	}
}
