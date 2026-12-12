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
	// FOG-BB-01: the two enemy counts in BaseBuilderBotModuleCA that read the live world must count only enemies
	// this player can see now, the same test the enemy-yard scan uses. These are source pins, as the other BaseBuilder
	// fog pins are; a behaviour test (an unseen enemy does not change the yard choice or the sell decision) needs a
	// live world fixture and is not written here.
	[TestFixture]
	public class BaseBuilderFogBb01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file));

		[Test]
		public void ResourceYardScoringCountsOnlyEnemiesThisPlayerCanSee()
		{
			var b = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(b, Does.Contain(".Count(a => a.Owner.RelationshipWith(player) == PlayerRelationship.Enemy && (!FogSeenOnly || a.CanBeViewedByPlayer(player))) - refs;"));
			Assert.That(b, Does.Not.Contain(".Count(a => a.Owner.RelationshipWith(player) == PlayerRelationship.Enemy) - refs;"), "the unfiltered enemy count is gone");
		}

		[Test]
		public void SellDecisionCountsOnlyEnemyUnitsThisPlayerCanSee()
		{
			var b = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(b, Does.Contain(".Where(a => IsEnemyGroundUnit(a) && (!FogSeenOnly || a.CanBeViewedByPlayer(player))).ToList();"));
			Assert.That(b, Does.Not.Contain(".Where(IsEnemyGroundUnit).ToList();"), "the unfiltered enemy list is gone");
			Assert.That(b, Does.Contain(".Where(IsAllyGroundUnit).ToList();"), "the ally count is unchanged");
		}

		[Test]
		public void TheFogFilterIsGenericbotOnlyAndDefaultsOff()
		{
			var b = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(b, Does.Contain("public readonly bool FogSeenOnlyEnemies = false;"));
			Assert.That(b, Does.Contain("public bool FogSeenOnly => Info.FogSeenOnlyEnemies && switchesActive;"));
		}
	}
}
