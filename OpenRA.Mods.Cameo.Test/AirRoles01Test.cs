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
	// AIR-ROLES-01 (bomber part): bombers take no opportunity target. The generic fallback is gone from the bomber idle state; with no
	// strategic target the team returns to base once and re-pools, so it never sits idle on a stale target.
	[TestFixture]
	public sealed class AirRoles01Test
	{
		const string Doctrine = "mods/CA/Traits/BotModules/Squads/States/AirDoctrineStatesCA.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheBomberIdleStateTakesNoOpportunityTarget()
		{
			var doc = Source(Doctrine);
			var start = doc.IndexOf("class BomberIdleStateCA", StringComparison.Ordinal);
			var end = doc.IndexOf("static Actor FindBomberTarget", start, StringComparison.Ordinal);

			Assert.That(start, Is.GreaterThan(0));
			Assert.That(end, Is.GreaterThan(start));
			Assert.That(doc.Substring(start, end - start), Does.Not.Contain("FindDefenselessTarget"), "no generic opportunity fallback for bombers");
		}

		[Test]
		public void TheBomberReturnsToBaseOnceWhenNoStrategicTargetAndReArmsTheEpisode()
		{
			var doc = Source(Doctrine);
			var start = doc.IndexOf("class BomberIdleStateCA", StringComparison.Ordinal);
			var end = doc.IndexOf("static Actor FindBomberTarget", start, StringComparison.Ordinal);
			var body = doc.Substring(start, end - start);

			Assert.That(body, Does.Contain("bool returnedToPool;"));
			Assert.That(body, Does.Contain("if (!returnedToPool)\n\t\t\t\t{\n\t\t\t\t\treturnedToPool = true;\n\t\t\t\t\tRetreat(owner, flee: false, rearm: true, repair: true);"), "once per episode, then re-pooled");
			Assert.That(body, Does.Contain("returnedToPool = false;"), "a found target starts a new episode");
		}
	}
}
