#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// CAREER-RECORD-01: a finished normal game must be recorded. Capture used to reject player.Spectating,
	// which is true once WinState is set on a non-mission map. These are TEXT PINS on the source; Capture
	// needs a World to run, so a behaviour test is not written here.
	[TestFixture]
	public sealed class CareerRecordSpectatorTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void SpectatingIsNoLongerACaptureGate()
		{
			var src = Source("mods/Cameo/Traits/CameoCareerRecorder.cs");
			Assert.That(src, Does.Not.Contain("player.Spectating"));
		}

		[Test]
		public void TheRemainingCaptureGatesAreKept()
		{
			var src = Source("mods/Cameo/Traits/CameoCareerRecorder.cs");
			Assert.That(src, Does.Contain("if (world.Type != WorldType.Regular || world.IsReplay || player == null ||"));
			Assert.That(src, Does.Contain("player.NonCombatant || player.IsBot)"));
		}
	}
}
