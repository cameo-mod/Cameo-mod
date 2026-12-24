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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;

namespace OpenRA.Mods.Cameo.Test
{
	// FOG-DEFENCE-TARGET-01 (Leader order after CHATGPT_03_VERIFY_01 section 9, R03-10 side): the defence placement's "closest enemy structure" anchor
	// (BaseBuilderQueueManagerCA, the BuildingType.Defense fallback and the crawl base-cell fallback) must come from what the bot OBSERVED: enemy buildings in sight now plus
	// remembered frozen ghosts. The choice is a pure function of those observations, so a hidden building cannot move it; the world scan stays reachable only with the row off (classic).
	[TestFixture]
	public sealed class FogDefenceTargetTest
	{
		const int Cell = 1024;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static ObservedDefenceTarget.Sighting At(uint id, long xCells, long yCells) => new(id, new WPos((int)(xCells * Cell), (int)(yCells * Cell), 0));

		static string Helper()
		{
			var manager = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			var start = manager.IndexOf("\t\tCPos? ClosestEnemyBuildingCell(CPos from)\n", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0), "the helper exists");
			var end = manager.IndexOf("\t\t(CPos? Location, CPos? BaseCenter, int Variant) ChooseBuildLocation(", start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start));
			return manager.Substring(start, end - start);
		}

		[Test]
		public void TheNearestSightingWinsBySquaredDistanceFromTheDefenceCentre()
		{
			var from = new WPos(0, 0, 0);
			var best = ObservedDefenceTarget.Closest(new[] { At(1, 30, 0), At(2, 8, 6), At(3, 0, 11) }, from);

			Assert.That(best.Value.Id, Is.EqualTo(2u), "8,6 is 10 cells away, 0,11 is 11, 30,0 is 30");
		}

		[Test]
		public void ATieGoesToTheLowestIdWhateverTheListingOrder()
		{
			var from = new WPos(0, 0, 0);
			var a = At(7, 10, 0);
			var b = At(3, 0, 10);
			var c = At(9, -10, 0);

			foreach (var order in new[] { new[] { a, b, c }, new[] { c, b, a }, new[] { b, a, c }, new[] { a, c, b } })
				Assert.That(ObservedDefenceTarget.Closest(order, from).Value.Id, Is.EqualTo(3u), string.Join(",", order.Select(s => s.Id)));
		}

		[Test]
		public void NoSightingMeansNoAnchorSoThePlacementFallsBackToTheBaseCentre()
		{
			Assert.That(ObservedDefenceTarget.Closest(Array.Empty<ObservedDefenceTarget.Sighting>(), new WPos(0, 0, 0)), Is.Null);
			Assert.That(ObservedDefenceTarget.Closest(new List<ObservedDefenceTarget.Sighting>(), new WPos(5 * Cell, 5 * Cell, 0)), Is.Null);
		}

		// The hidden-world fixture the census asked for: two worlds with identical observations and a different hidden state give the same anchor.
		// A record that never reaches RememberedCandidate (wholly shrouded, hidden by a modifier, not an enemy, not a building, a husk, invalid) is not a sighting.
		[Test]
		public void AHiddenOrNeverSeenBuildingNeverMovesTheAnchor()
		{
			var from = new WPos(0, 0, 0);

			// (id, cells away, valid, ghostShown, hidden, enemy, building, husk, shrouded)
			var records = new (uint Id, long X, bool Valid, bool Ghost, bool Hidden, bool Enemy, bool Building, bool Husk, bool Shrouded)[]
			{
				(10, 40, true, true, false, true, true, false, false),    // remembered, far: the only real sighting
				(11, 5, true, true, false, true, true, false, true),      // closer, but the record is wholly in shroud: never a memory of the place
				(12, 6, true, true, true, true, true, false, false),      // closer, hidden by a visibility modifier
				(13, 7, true, true, false, false, true, false, false),    // closer, not an enemy
				(14, 8, true, true, false, true, false, false, false),    // closer, not a building
				(15, 9, true, true, false, true, true, true, false),      // closer, a husk
				(16, 3, false, true, false, true, true, false, false),    // closer, invalid record
				(17, 4, true, false, false, true, true, false, false),    // closer, ghost not shown (in sight: the live scan speaks for it, not the record)
			};

			var observed = records
				.Where(r => ObservedMine.RememberedCandidate(r.Valid, r.Ghost, r.Hidden, r.Enemy, r.Building, r.Husk, r.Shrouded))
				.Select(r => At(r.Id, r.X, 0)).ToList();

			Assert.That(observed.Select(s => s.Id), Is.EqualTo(new[] { 10u }));
			Assert.That(ObservedDefenceTarget.Closest(observed, from).Value.Id, Is.EqualTo(10u), "every closer record is excluded, so the far remembered one is the anchor");

			// An enemy building that was never seen has no record and is not in sight: it is not an input at all (the helper's observed branch
			// is pinned below to read nothing else), so the answer cannot depend on it, wherever it stands.
		}

		[Test]
		public void ASightingInViewAndARememberedOneCompeteOnDistance()
		{
			var from = new WPos(0, 0, 0);

			Assert.That(ObservedDefenceTarget.Closest(new[] { At(20, 12, 0), At(21, 25, 0) }, from).Value.Id, Is.EqualTo(20u), "the nearer one in sight wins over a farther memory");
			Assert.That(ObservedDefenceTarget.Closest(new[] { At(20, 25, 0), At(21, 12, 0) }, from).Value.Id, Is.EqualTo(21u), "a nearer memory wins over a farther one in sight");
		}

		[Test]
		public void BothDefencePlacementSitesUseTheHelperAndTheWorldScanLivesOnlyInsideTheRowOffBranch()
		{
			var manager = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");

			Assert.That(manager, Does.Contain("var targetCell = ClosestEnemyBuildingCell(defenseCenter) ?? baseCenter;"));
			Assert.That(manager, Does.Contain("targetCell = ClosestEnemyBuildingCell(crawlDefenseCenter) ?? baseCenter;"));
			Assert.That(manager.Split(new[] { "ClosestEnemyBuildingCell(" }, StringSplitOptions.None).Length - 1, Is.EqualTo(3), "the definition and the two sites");

			// the old inline scans are gone from the placement switch; the one remaining is the legacy branch of the helper
			Assert.That(manager, Does.Not.Contain(".ClosestToIgnoringPath(world.Map.CenterOfCell(defenseCenter))"));
			Assert.That(manager, Does.Not.Contain(".ClosestToIgnoringPath(world.Map.CenterOfCell(crawlDefenseCenter))"));
			Assert.That(manager.Split(new[] { "world.ActorsHavingTrait<Building>()\n\t\t\t\t\t.Where(a => !a.Disposed && player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy)" }, StringSplitOptions.None).Length - 1,
				Is.EqualTo(1), "the legacy scan, byte for byte, once");

			var body = Helper();
			var legacy = body.Substring(0, body.IndexOf("if (defenceSightingsTick != world.WorldTick)", StringComparison.Ordinal));
			Assert.That(legacy, Does.Contain("if (!FogDefenceTargetOn)"));
			Assert.That(legacy, Does.Contain("world.ActorsHavingTrait<Building>()"));
			Assert.That(legacy, Does.Contain("return closestEnemy?.Location;"));
		}

		[Test]
		public void TheObservedBranchReadsOnlyWhatIsInSightOrRememberedAndNeverTheLiveActorBehindARecord()
		{
			var body = Helper();
			var observed = body.Substring(body.IndexOf("if (defenceSightingsTick != world.WorldTick)", StringComparison.Ordinal));

			// live buildings: in the world, alive, an enemy, and actually visible (the engine's own test)
			Assert.That(observed, Does.Contain("!a.IsInWorld || a.IsDead || player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy || !a.CanBeViewedByPlayer(player)"));

			// remembered buildings: the FOG-FROZEN-01 predicate over the record's own state, read at its recorded centre
			Assert.That(observed, Does.Contain("ObservedMine.RememberedCandidate(fa.IsValid, fa.Visible, fa.Hidden, enemyOwner, fa.Info.HasTraitInfo<BuildingInfo>(), fa.Info.HasTraitInfo<HuskInfo>(), fa.Shrouded)"));
			Assert.That(observed, Does.Contain("new ObservedDefenceTarget.Sighting(fa.ID, fa.CenterPosition)"));

			// nothing in the observed branch touches the live actor behind a record (its death, its owner change, its position) or the legacy Location read
			Assert.That(observed, Does.Not.Contain("fa.Actor"));
			Assert.That(observed, Does.Not.Contain("closestEnemy"));
			Assert.That(observed, Does.Not.Contain(".Location"));
			Assert.That(observed.Split(new[] { "ActorsHavingTrait" }, StringSplitOptions.None).Length - 1, Is.EqualTo(1), "one world enumeration, filtered before use");
		}

		[Test]
		public void TheRowIsOffByDefaultArmedByTheSwitchAblatableGenericOnlyAndRegistered()
		{
			var module = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(module, Does.Contain("public readonly bool FogObservedDefenceTarget = false;"));
			Assert.That(module, Does.Contain("public bool FogObservedDefenceTargetArmed => Info.FogObservedDefenceTarget && switchesActive;"));

			var manager = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(manager, Does.Contain("bool FogDefenceTargetOn => baseBuilder.FogObservedDefenceTargetArmed && !ablateFogDefenceTarget.Off(player, AblationIds.FogDefenceTarget);"));
			Assert.That(manager, Does.Contain("AblationLatch ablateFogDefenceTarget;"));
			Assert.That(manager.Split(new[] { "FogDefenceTargetOn" }, StringSplitOptions.None).Length - 1, Is.EqualTo(2), "declared once, read once (the helper)");

			var player = MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes;
			var generic = player.Single(n => n.Key == "BaseBuilderBotModuleCA@generic").Value.Nodes;
			Assert.That(generic.Single(n => n.Key == "FogObservedDefenceTarget").Value.Value, Is.EqualTo("true"), "S6-1 (Orchestrator 2026-12-19): armed for the generic bot; the RC1 off ruling is over");
			foreach (var o in player.Where(n => n.Key.StartsWith("BaseBuilderBotModuleCA", StringComparison.Ordinal) && n.Key != "BaseBuilderBotModuleCA@generic"))
				Assert.That(o.Value.Nodes.Any(n => n.Key == "FogObservedDefenceTarget"), Is.False, o.Key + ": classic keeps the world scan");

			Assert.That(AblationIds.FogDefenceTarget, Is.EqualTo("fog_defence_target"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("fog_defence_target"));
		}
	}
}
