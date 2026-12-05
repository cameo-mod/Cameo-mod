#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;
using Policy = OpenRA.Mods.Cameo.Traits.BotModules.ExpansionPlannerBotModule.ExpandFixPolicy;

namespace OpenRA.Mods.Cameo.Test
{
	// EXPAND-FIX-01 (RCA EXPAND_RCA_CODE_01, playtest 2026-12-04): pure rules of F1-F4, and source pins for their wiring, defaults, yaml arming and ablation rows.
	[TestFixture]
	public sealed class ExpandFix01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Planner() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");

		static string Fix() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.ExpandFix.cs");

		// ---- F1: the hops the gate sees ----

		[Test]
		public void AccessHopsIsTheOwnMeasureWithoutAnAlliedYard()
		{
			Assert.That(Policy.AccessHops(5, -1, 6, 4), Is.EqualTo(5));
		}

		[Test]
		public void AccessHopsTakesTheAlliedYardWhenItIsCloser()
		{
			var own = ExpansionPlannerBotModule.Hops(40, 6, 4);
			var allied = ExpansionPlannerBotModule.Hops(10, 6, 4);
			Assert.That(allied, Is.LessThan(own));
			Assert.That(Policy.AccessHops(own, 10, 6, 4), Is.EqualTo(allied));
		}

		[Test]
		public void AccessHopsNeverRaisesTheOwnMeasure()
		{
			var own = ExpansionPlannerBotModule.Hops(8, 6, 4);
			Assert.That(Policy.AccessHops(own, 60, 6, 4), Is.EqualTo(own));
		}

		[Test]
		public void AnAlliedYardCanTurnAFarFieldIntoAShortOneForTheGate()
		{
			// Own yards are 40 cells away (hops 8), an allied yard 4 cells away: the field is no MCV target (hops below the minimum).
			var minHops = 3;
			var ownHops = ExpansionPlannerBotModule.Hops(40, 6, 4);
			Assert.That(ExpansionPlannerBotModule.McvLongSiteEligible(ownHops, minHops, false, false, false, false), Is.True, "legacy: the allied yard is invisible");
			var seen = Policy.AccessHops(ownHops, 4, 6, 4);
			Assert.That(ExpansionPlannerBotModule.McvLongSiteEligible(seen, minHops, false, false, false, false), Is.False, "F1: the allied yard is access");
		}

		[Test]
		public void TheHopsOverloadAgreesWithTheFieldOverload()
		{
			var field = new ExpansionPlannerBotModule.FieldScore(1, new CPos(10, 10), 100, 5, 0, 0, 1.0);
			foreach (var (shortCrawl, active, parked, reserved) in new[] { (false, false, false, false), (true, false, false, false), (false, true, false, false), (false, false, true, false), (false, false, false, true) })
				Assert.That(ExpansionPlannerBotModule.McvLongSiteEligible(field.Hops, 3, shortCrawl, active, parked, reserved),
					Is.EqualTo(ExpansionPlannerBotModule.McvLongSiteEligible(field, 3, shortCrawl, active, parked, reserved)));
		}

		[Test]
		public void NearestDistanceIsTheClosestCellOrMinusOne()
		{
			Assert.That(Policy.NearestDistance(new CPos(0, 0), null), Is.EqualTo(-1));
			Assert.That(Policy.NearestDistance(new CPos(0, 0), Array.Empty<CPos>()), Is.EqualTo(-1));
			Assert.That(Policy.NearestDistance(new CPos(0, 0), new[] { new CPos(30, 0), new CPos(0, 9) }), Is.EqualTo(9));
		}

		// ---- F2: exclusion ----

		[Test]
		public void ReservationRadiusIsClaimRadiusWithTheRowOffAndTheWiderRangeWithItOn()
		{
			Assert.That(Policy.ReservationRadius(false, 8, 14), Is.EqualTo(8));
			Assert.That(Policy.ReservationRadius(true, 8, 14), Is.EqualTo(14));
			Assert.That(Policy.ReservationRadius(true, 20, 14), Is.EqualTo(20), "never narrower than the claim radius");
		}

		[Test]
		public void AnAlliedYardWithinTheRangeExcludesTheField()
		{
			var yards = new[] { new CPos(50, 50) };
			Assert.That(Policy.AllyExcluded(new CPos(50, 40), yards, Array.Empty<CPos>(), 14, 8), Is.True);
			Assert.That(Policy.AllyExcluded(new CPos(50, 30), yards, Array.Empty<CPos>(), 14, 8), Is.False);
		}

		[Test]
		public void AnAlliedRefineryUsesTheClaimRadiusNotTheWideRange()
		{
			var refineries = new[] { new CPos(50, 50) };
			Assert.That(Policy.AllyExcluded(new CPos(50, 43), Array.Empty<CPos>(), refineries, 14, 8), Is.True);
			Assert.That(Policy.AllyExcluded(new CPos(50, 40), Array.Empty<CPos>(), refineries, 14, 8), Is.False, "ten cells from a refinery is not its field");
		}

		[Test]
		public void NoAlliedAssetsExcludeNothing()
		{
			Assert.That(Policy.AllyExcluded(new CPos(1, 1), null, null, 14, 8), Is.False);
			Assert.That(Policy.AllyExcluded(new CPos(1, 1), Array.Empty<CPos>(), Array.Empty<CPos>(), 14, 8), Is.False);
		}

		// ---- F3: published leases ----

		[Test]
		public void APublishedLeaseIsReadWhileFreshAndIgnoredAfterTheTtl()
		{
			Assert.That(Policy.LeaseFresh(1000, 1000, 200), Is.True);
			Assert.That(Policy.LeaseFresh(1200, 1000, 200), Is.True);
			Assert.That(Policy.LeaseFresh(1201, 1000, 200), Is.False);
		}

		// ---- F4: the base fallback ----

		[Test]
		public void TheBaseFallbackIsForAnMcvWithNoLeaseAndNoYardOrMcvAtTheBase()
		{
			Assert.That(Policy.FallbackAllowed(false, false, false), Is.True);
			Assert.That(Policy.FallbackAllowed(true, false, false), Is.False, "an MCV that holds a lease is already going somewhere");
			Assert.That(Policy.FallbackAllowed(false, true, false), Is.False, "an own yard stands at the base");
			Assert.That(Policy.FallbackAllowed(false, false, true), Is.False, "another own MCV is at the base");
		}

		// ---- wiring, defaults, arming ----

		[Test]
		public void EverySwitchIsOffInCodeAndArmedInTheGenericYaml()
		{
			var planner = Planner();
			foreach (var name in new[] { "McvAllyAccess", "McvAllyExclusion", "McvLeasePublish", "McvFallbackGuard" })
			{
				Assert.That(planner, Does.Contain("public readonly bool " + name + " = false;"), name + " is off in code");
				Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\t" + name + ": true"), name + " is armed in the generic yaml");
			}

			Assert.That(planner, Does.Contain("public readonly int McvLeasePublishTtlReplans = 4;"));
			Assert.That(planner, Does.Contain("public readonly int McvFallbackBaseRadiusCells = 20;"));
		}

		[Test]
		public void EverySwitchHasItsOwnAblationRow()
		{
			var fix = Fix();
			Assert.That(fix, Does.Contain("AblationIds.McvAllyAccess"));
			Assert.That(fix, Does.Contain("AblationIds.McvAllyExclusion"));
			Assert.That(fix, Does.Contain("AblationIds.McvLeasePublish"));
			Assert.That(fix, Does.Contain("AblationIds.McvFallbackGuard"));
			var ids = Source("mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.ExpandFix01.cs");
			Assert.That(ids, Does.Contain("\"mcv_ally_access\""));
			Assert.That(ids, Does.Contain("\"mcv_ally_exclusion\""));
			Assert.That(ids, Does.Contain("\"mcv_lease_publish\""));
			Assert.That(ids, Does.Contain("\"mcv_fallback_guard\""));
		}

		[Test]
		public void F1NeedsTheAllyBuildConditionOfTheCrawlAnchor()
		{
			Assert.That(Fix(), Does.Contain("bool McvAllyAccessOn => Info.McvAllyAccess && CrawlAllyAnchorOn &&"));
		}

		[Test]
		public void TheGateReadsTheLegacyValuesWhenTheContextIsNull()
		{
			var planner = Planner();
			Assert.That(planner, Does.Contain("TakenByMcvSite(field.Center, reservationCenters, x?.ReservationRadius ?? Info.ClaimRadiusCells)"));
			Assert.That(planner, Does.Contain("IsShortCrawlField(field.Center, x?.Anchors ?? ownYardCells)"));
			Assert.That(planner, Does.Contain(": field.Hops;"), "the field's own hops without F1");
			Assert.That(Fix(), Does.Contain("if (!access && !exclusion)\n\t\t\t\treturn expandContext = null;"), "both rows off = no context");
		}

		[Test]
		public void TheCenterGateAndTheReservedTestUseTheSameContext()
		{
			var planner = Planner();
			Assert.That(planner, Does.Contain("var x = ExpandContext();\n\t\t\tIReadOnlyList<CPos> anchors = x?.Anchors ?? ownYardCells;"));
			Assert.That(planner, Does.Contain("TakenByMcvSite(center, ActiveMcvReservationCenters(exceptMcvId), McvReservationRadius());"));
		}

		[Test]
		public void F3PublishesEveryReplanAndF2ReadsTheBoard()
		{
			var planner = Planner();
			Assert.That(planner, Does.Contain("ownYardCells = yardCells;\n\n\t\t\t// EXPAND-FIX-01 F3"));
			Assert.That(planner, Does.Contain("PublishMcvLeases();"));
			Assert.That(planner, Does.Contain("if (McvAllyExclusionOn)\n\t\t\t\tcenters.AddRange(AlliedPublishedLeaseCenters());"));
			var fix = Fix();
			Assert.That(fix, Does.Contain("board.Sites.Remove(player);"), "the row off removes the own entry");
			Assert.That(fix, Does.Contain("owner == player || !owner.IsAlliedWith(player) || owner.WinState != WinState.Undefined"), "only living allies are read");
		}

		[Test]
		public void F3LeavesTheExpansionClaimRegistryAndItsSaveAlone()
		{
			// The claim registry carries save invariants (actor claims need a saved MCV) and the request/bind machine; a published lease is a separate read-only board.
			var fix = Fix();
			Assert.That(fix, Does.Not.Contain("ExpansionClaims"));
			Assert.That(fix, Does.Not.Contain("ExpansionSave"));
		}

		[Test]
		public void F4GuardsTheSafePathBaseFallbackBeforeItRoutesTheMcv()
		{
			var safe = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.McvSafe.cs");
			var guard = safe.IndexOf("if (McvFallbackGuardOn && !McvFallbackAllowed(mcv))", StringComparison.Ordinal);
			var route = safe.IndexOf("McvSafeRoute(ctx, mcv, baseCenter.Value, false, out var route);", StringComparison.Ordinal);
			Assert.That(guard, Is.GreaterThan(0));
			Assert.That(guard, Is.LessThan(route), "the guard returns before any order or lease change");
		}

		[Test]
		public void TheVisibleAlliedAssetsAreReadOnlyThroughTheVisibilityCheck()
		{
			var fix = Fix();
			Assert.That(fix, Does.Contain("a.Owner.RelationshipWith(player) == PlayerRelationship.Ally && a.CanBeViewedByPlayer(player)"));
			Assert.That(fix, Does.Contain("const int AlliedAssetsRefreshTicks = 25;"), "the scan stays off the hot path");
		}
	}
}
