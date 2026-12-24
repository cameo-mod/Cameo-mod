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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class FireRejoin01Test
	{
		static string Read(string path) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source",
			"mods", "CA", "Traits", "BotModules", path)).Replace("\r\n", "\n");

		[TestCase("EndRejoin(owner, RejoinExit.Home);")]
		[TestCase("EndRejoin(owner, RejoinExit.Disbanded);")]
		[TestCase("EndRejoin(owner, RejoinExit.Unreachable);")]
		[TestCase("EndRejoin(owner, RejoinExit.StandOff);")]
		[TestCase("EndRejoin(owner, RejoinExit.Replaced);")]
		[TestCase("EndRejoin(owner, reason, arrived, eligible);")]
		[TestCase("public void Deactivate(SquadCA owner) => EndRejoin(owner, RejoinExit.StateLeft);")]
		public void MarchReleasesOnEachExit(string text)
		{
			Assert.That(Read("Squads/States/GroundStatesCA.cs"), Does.Contain(text));
		}

		[Test]
		public void ExitCountsAndFireOwnership()
		{
			var ground = Read("Squads/States/GroundStatesCA.cs");
			var fire = Read("SquadManagerBotModuleCA.SquadFire.cs");
			Assert.That(ground.Split("EndRejoin(").Length - 1, Is.EqualTo(8)); // Includes declaration.
			Assert.That(fire.Split("EndRejoin(").Length - 1, Is.EqualTo(1));
			Assert.That(fire, Does.Contain("march.EndRejoin(squad, RejoinExit.StateLeft);"));
			Assert.That(ground, Does.Contain("if (owner.SquadManager.RejoinFireOwned(a))\n\t\t\t\t\t\tcontinue;"));
			Assert.That(ground, Does.Contain("owner.SquadManager.RejoinReady(arrived, arrivedValue)"));
		}

		[Test]
		public void ZeroWaitStillResumesCompleteWave()
		{
			var clock = new FireRejoinClock();
			clock.Begin(100, 0);
			Assert.That(clock.Decide(101, 2, 2, true), Is.EqualTo(RejoinExit.Resume));
			Assert.That(clock.Decide(101, 1, 2, true), Is.EqualTo(RejoinExit.Expired));
		}

		[TestCase(RejoinExit.Home)]
		[TestCase(RejoinExit.Replaced)]
		[TestCase(RejoinExit.Disbanded)]
		[TestCase(RejoinExit.StateLeft)]
		[TestCase(RejoinExit.StandOff)]
		[TestCase(RejoinExit.Unreachable)]
		[TestCase(RejoinExit.Resume)]
		[TestCase(RejoinExit.Expired)]
		[TestCase(RejoinExit.BelowMinimum)]
		public void TerminalExitReleasesOnce(RejoinExit reason)
		{
			var clock = new FireRejoinClock();
			clock.Begin(10, 250);
			Assert.That(clock.End(reason), Is.True);
			Assert.That(clock.Active, Is.False);
			Assert.That(clock.End(reason), Is.False);
			clock.Begin(20, 10);
			Assert.That(clock.Deadline, Is.EqualTo(30));
		}

		[Test]
		public void HitsDoNotExtendWaitAndBelowMinimumCannotResume()
		{
			var clock = new FireRejoinClock();
			clock.Begin(100, 25);
			clock.Begin(120, 500);
			Assert.That(clock.End(clock.Decide(120, 1, 2, true)), Is.False);
			Assert.That(clock.Active, Is.True);
			Assert.That(clock.Decide(125, 1, 2, true), Is.EqualTo(RejoinExit.Expired));
			Assert.That(clock.Decide(125, 2, 2, false), Is.EqualTo(RejoinExit.BelowMinimum));
			Assert.That(clock.Decide(125, 2, 2, true), Is.EqualTo(RejoinExit.Resume));
			Assert.That(clock.Decide(126, 2, 2, true), Is.EqualTo(RejoinExit.Resume));
			Assert.That(clock.Decide(120, 1, 2, false), Is.EqualTo(RejoinExit.BelowMinimum));
			Assert.That(clock.Decide(120, 0, 0, false), Is.EqualTo(RejoinExit.Disbanded));
		}
	}
}
