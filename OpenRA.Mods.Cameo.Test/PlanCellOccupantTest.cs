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
			// Scoped to the CrawlOccupantCause body: the rest of the DEV-log file may read relations for other reasons.
			var start = log.IndexOf("int CrawlOccupantCause(Actor a)", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "CrawlOccupantCause not found in the DEV-log file");
			var bodyOpen = log.IndexOf('{', start);
			var bodyClose = log.IndexOf('}', bodyOpen);
			var body = log.Substring(bodyOpen, bodyClose - bodyOpen + 1);
			Assert.That(body, Does.Not.Contain("player.RelationshipWith(a.Owner)"));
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
