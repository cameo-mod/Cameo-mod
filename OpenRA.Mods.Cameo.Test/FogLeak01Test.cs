#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// FOG-LEAK-01: the enemy aim and the base-builder reads name only enemy structures this player sees now or remembers.
	// Seam tests pin the rule; one source pin per site pins that the site reads the seam (no headless world fixture).
	[TestFixture]
	public sealed class FogLeak01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static System.Collections.Immutable.ImmutableArray<MiniYamlNode> Player() => MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes;

		static readonly WPos Origin = new WPos(0, 0, 0);

		[Test]
		public void AModifierHiddenSnapshotNeverCountsOrProduces()
		{
			// A structure hidden by a visibility modifier, never observed: its footprint fogs later, so the record reads remembered (Visible) but Hidden.
			// The consumers pass FogRememberedUsable(valid, hidden) as the remembered flag; a hidden record must reach the seam as false.
			Assert.That(BaseBuilderQueueEvalCA.FogRememberedUsable(true, true), Is.False, "a hidden record is not usable");
			Assert.That(BaseBuilderQueueEvalCA.FogSafeSighting(true, false, BaseBuilderQueueEvalCA.FogRememberedUsable(true, true)), Is.False, "a hidden, never-observed snapshot never counts or produces");
			Assert.That(BaseBuilderQueueEvalCA.FogRememberedUsable(false, false), Is.False, "an invalid record is not usable");
			Assert.That(BaseBuilderQueueEvalCA.FogSafeSighting(true, false, BaseBuilderQueueEvalCA.FogRememberedUsable(true, false)), Is.True, "an unhidden remembered enemy still counts");
		}

		[Test]
		public void OnlyAnEnemyThatIsSeenOrRememberedPasses()
		{
			Assert.That(BaseBuilderQueueEvalCA.FogSafeSighting(true, true, false), Is.True, "visible enemy");
			Assert.That(BaseBuilderQueueEvalCA.FogSafeSighting(true, false, true), Is.True, "remembered enemy");
			Assert.That(BaseBuilderQueueEvalCA.FogSafeSighting(true, false, false), Is.False, "unseen live enemy never passes");
			Assert.That(BaseBuilderQueueEvalCA.FogSafeSighting(false, true, false), Is.False, "visible ally or own never passes");
			Assert.That(BaseBuilderQueueEvalCA.FogSafeSighting(false, false, true), Is.False, "remembered ally or own never passes");
		}

		[Test]
		public void AnUnseenEnemyNeverBecomesTheAim()
		{
			var sightings = new[] { (new WPos(1024, 0, 0), new CPos(5, 5), true, false, false) };
			Assert.That(BaseBuilderQueueEvalCA.FogSafeEnemyAimCell(sightings, Origin), Is.Null);
		}

		[Test]
		public void ARememberedEnemyAimsAtItsLastSeenCell()
		{
			var sightings = new[] { (new WPos(2048, 0, 0), new CPos(7, 3), true, false, true) };
			Assert.That(BaseBuilderQueueEvalCA.FogSafeEnemyAimCell(sightings, Origin), Is.EqualTo(new CPos(7, 3)));
		}

		[Test]
		public void TheNearestSeenOrRememberedEnemyWinsOverAnUnseenOne()
		{
			var sightings = new[]
			{
				(new WPos(256, 0, 0), new CPos(1, 1), true, false, false),   // nearest, but unseen
				(new WPos(4096, 0, 0), new CPos(9, 9), true, true, false),   // visible, farther
				(new WPos(2048, 0, 0), new CPos(4, 4), true, false, true),   // remembered, nearer than the visible one
			};
			Assert.That(BaseBuilderQueueEvalCA.FogSafeEnemyAimCell(sightings, Origin), Is.EqualTo(new CPos(4, 4)));
		}

		[Test]
		public void AnAllyNeverBecomesTheAim()
		{
			var sightings = new[] { (new WPos(128, 0, 0), new CPos(2, 2), false, true, false) };
			Assert.That(BaseBuilderQueueEvalCA.FogSafeEnemyAimCell(sightings, Origin), Is.Null);
		}

		[Test]
		public void TiesGoToTheLowerRowThenTheLowerColumn()
		{
			var sightings = new[]
			{
				(new WPos(512, 0, 0), new CPos(8, 2), true, true, false),
				(new WPos(512, 0, 0), new CPos(3, 2), true, true, false),
				(new WPos(512, 0, 0), new CPos(9, 1), true, true, false),
			};
			Assert.That(BaseBuilderQueueEvalCA.FogSafeEnemyAimCell(sightings, Origin), Is.EqualTo(new CPos(9, 1)));
		}

		[Test]
		public void SiteA_DefenceAimReadsTheSeam()
		{
			var qm = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(qm, Does.Contain("var targetCell = EnemyAimCell(defenseCenter, baseCenter);"));
			Assert.That(qm, Does.Contain("BaseBuilderQueueEvalCA.FogSafeEnemyAimCell(FogSightings(), world.Map.CenterOfCell(origin))"));
				Assert.That(qm, Does.Contain("BaseBuilderQueueEvalCA.FogRememberedUsable(fa.IsValid, fa.Hidden) && fa.Info.HasTraitInfo<BuildingInfo>()"));
			Assert.That(qm, Does.Contain("bool FogSafeEnemyAimOn => baseBuilder.FogSafeEnemyAimArmed && !ablateFogSafeEnemyAim.Off(player, AblationIds.FogSafeEnemyAim);"));
		}

		[Test]
		public void SiteB_RefineryFallbackReadsTheSeam()
		{
			var qm = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(qm, Does.Contain("targetCell = EnemyAimCell(crawlDefenseCenter, baseCenter);"));
			Assert.That(qm, Does.Not.Contain("ClosestToIgnoringPath(world.Map.CenterOfCell(crawlDefenseCenter))"), "the live query is off-path only, inside EnemyAimCell");
		}

		[Test]
		public void SiteC1_YardScoringCountsSeenOrRememberedEnemiesOnly()
		{
			var bb = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(bb, Does.Contain("var suitable = -EnemyCountNear(conyard.CenterPosition, WDist.FromCells(Info.MaxBaseRadius)) - refs;"));
			Assert.That(bb, Does.Contain("layer.FrozenActorsInCircle(world, at, radius).Count(fa => BaseBuilderQueueEvalCA.FogRememberedUsable(fa.IsValid, fa.Hidden) && BaseBuilderQueueEvalCA.FogSafeSighting(fa.Owner.RelationshipWith(player) == PlayerRelationship.Enemy, false, true))"));
			Assert.That(bb, Does.Contain("a.CanBeViewedByPlayer(player), false));"));
		}

		[Test]
		public void SiteC2_SellScanCountsOnlySeenEnemyUnits()
		{
			var bb = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(bb, Does.Contain(".Where(u => FogSafeBaseBuilderOn ? IsEnemyGroundUnit(u) && u.CanBeViewedByPlayer(player) : IsEnemyGroundUnit(u)).ToList();"));
		}

		[Test]
		public void SiteC3_LocomotorReadsOnlySeenOrRememberedEnemyProduction()
		{
			var bb = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(bb, Does.Contain("produces.UnionWith(FogRememberedEnemyProduces(producer));"));
			Assert.That(bb, Does.Contain("x.Actor.CanBeViewedByPlayer(producer.Owner), false))"));
			Assert.That(bb, Does.Contain("foreach (var info in fa.Info.TraitInfos<ProductionInfo>())"));
				Assert.That(bb, Does.Contain("BaseBuilderQueueEvalCA.FogRememberedUsable(fa.IsValid, fa.Hidden) && BaseBuilderQueueEvalCA.FogSafeSighting(producer.Owner"));
		}

		[Test]
		public void TheGuardOnTheExpansionSafetyLineIsUnchanged()
		{
			// ExpansionSafety01Test.cs:101 asserts this literal; the line must keep its text.
			var bb = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(bb, Does.Contain("IsEnemyGroundUnit(a) && a.Info.HasTraitInfo<AttackBaseInfo>() && a.CanBeViewedByPlayer(player)"));
		}

		[Test]
		public void TheRowsAreOffInCodeAndArmedOnGenericbotOnly()
		{
			Assert.That(AblationIds.FogSafeEnemyAim, Is.EqualTo("fog_safe_enemy_aim"));
			Assert.That(AblationIds.FogSafeBaseBuilder, Is.EqualTo("fog_safe_basebuilder"));
			var bb = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(bb, Does.Contain("public readonly bool FogSafeEnemyAim = false;"));
			Assert.That(bb, Does.Contain("public readonly bool FogSafeBaseBuilder = false;"));

			var player = Player();
			var generic = player.Single(n => n.Key == "BaseBuilderBotModuleCA@generic").Value.Nodes;
			Assert.That(generic.Single(n => n.Key == "FogSafeEnemyAim").Value.Value, Is.EqualTo("true"));
			Assert.That(generic.Single(n => n.Key == "FogSafeBaseBuilder").Value.Value, Is.EqualTo("true"));
			foreach (var o in player.Where(n => n.Key.StartsWith("BaseBuilderBotModuleCA", StringComparison.Ordinal) && n.Key != "BaseBuilderBotModuleCA@generic"))
			{
				Assert.That(o.Value.Nodes.Any(n => n.Key == "FogSafeEnemyAim"), Is.False, o.Key);
				Assert.That(o.Value.Nodes.Any(n => n.Key == "FogSafeBaseBuilder"), Is.False, o.Key);
			}
		}
	}
}
