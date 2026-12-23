#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// DOCTRINE-FINISH-01 x AA-FIRST-01: which S9 types pass the doctrine hold, with the real choice of AA-FIRST-01.
	[TestFixture]
	public sealed class DoctrineAntiAir01Test
	{
		static readonly AaFirstCA.Defence[] Defences = [new("sam", true, true), new("turret", false, false)];
		static readonly HashSet<string> Buildable = ["sam", "turret"];

		[Test]
		public void AntiAirPassesWhileTheNeedIsUnmet() =>
			Assert.That(TierFinishHold.Passing(Buildable, AaFirstCA.First(Defences, 1, 1, 2)), Is.EqualTo(new[] { "sam" }));

		[Test]
		public void AGroundDefenceNeverPasses()
		{
			Assert.That(TierFinishHold.Passing(Buildable, AaFirstCA.First(Defences, 0, 0, 2)), Does.Not.Contain("turret"));
			Assert.That(TierFinishHold.Passing(Buildable, AaFirstCA.First(Defences, 2, 2, 2)), Is.Empty, "need met: all of S9 waits");
		}

		[Test]
		public void TheHoldReadsTheNeedOfAaFirst()
		{
			var join = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.DoctrineAntiAir01.cs"));
			Assert.That(join, Does.Contain("=> antiAir = AaFirstNames(buildableNames, true);"));
		}
	}
}
