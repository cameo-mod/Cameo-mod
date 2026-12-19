#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class PlanCellOccupantTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file));

		[Test]
		public void TheDevLogAndThePlannedCellRuleShareOneClassifier()
		{
			var log = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.CrawlExhaustedWhy.cs");
			Assert.That(log, Does.Contain("var relation = PlanCellOccupant.Of(player, a);"));
			Assert.That(log, Does.Not.Contain("player.RelationshipWith(a.Owner)"));
		}

		[Test]
		public void TheClassifierKeepsTheDevLogRelationRule()
		{
			var classifier = Source("mods/CA/Traits/BotModules/BotModuleLogic/PlanCellOccupant.cs");
			Assert.That(classifier, Does.Contain("if (occupant.Owner == player)"));
			Assert.That(classifier, Does.Contain("if (occupant.Owner.NonCombatant)"));
			Assert.That(classifier, Does.Contain("player.RelationshipWith(occupant.Owner)"));
		}
	}
}
