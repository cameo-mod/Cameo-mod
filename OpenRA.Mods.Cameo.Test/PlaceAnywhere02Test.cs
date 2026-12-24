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
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// PLACE-ANYWHERE-02 (ChatGPT S10 review, R_CHATGPT_S10_FABLE_01 A1/A2 + triage row 3; row place_anywhere_02): the whole-area search covers the engine's own placement domain.
	[TestFixture]
	public sealed class PlaceAnywhere02Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Queue() => Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");

		static string Anywhere() => Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.PlaceAnywhere01.cs");

		[Test]
		public void OnlyAnItemWithoutABuildableAreaRequirementGetsTheMapRectangleAndOnlyWithTheRow()
		{
			Assert.That(PlaceAnywhereCA.NeedsMapRect(true, false), Is.True, "A1: legal on any cell for the engine, so the whole map is its domain");
			Assert.That(PlaceAnywhereCA.NeedsMapRect(true, true), Is.False, "an item bound to a buildable area keeps the provider rectangles");
			Assert.That(PlaceAnywhereCA.NeedsMapRect(false, false), Is.False, "row off = PLACE-ANYWHERE-01");
		}

		[Test]
		public void AMapRectangleAfterTheProviderRectanglesMakesTheFarLegalCellReachableAndThePassComplete()
		{
			// Providers first (near cells win), then the map: a cell far from every provider is found; with nothing legal the pass is complete over the whole map.
			var rects = new[] { new PlaceAnywhereCA.Rect(10, 10, 4, 4), new PlaceAnywhereCA.Rect(0, 0, 40, 40) };
			var near = PlaceAnywhereCA.Scan(rects, default, 5000, new HashSet<CPos>(), c => c == new CPos(12, 12) || c == new CPos(1, 1));
			Assert.That(near.Found, Is.EqualTo((CPos?)new CPos(12, 12)), "the provider rectangle is scanned before the map");

			var far = PlaceAnywhereCA.Scan(rects, default, 5000, new HashSet<CPos>(), c => c == new CPos(39, 39));
			Assert.That(far.Found, Is.EqualTo((CPos?)new CPos(39, 39)));

			var none = PlaceAnywhereCA.Scan(rects, default, 5000, new HashSet<CPos>(), _ => false);
			Assert.That(none.Complete, Is.True);
			Assert.That(none.Tested, Is.EqualTo(1600), "every map cell once: the overlap with the provider rectangle is not tested twice");
		}

		[Test]
		public void TheProviderSignatureIsOrderFreeAndChangesWhenAProviderAppearsOrLeaves()
		{
			var a = PlaceAnywhereCA.ProviderSignature(new uint[] { 7, 12, 40 });
			Assert.That(PlaceAnywhereCA.ProviderSignature(new uint[] { 40, 7, 12 }), Is.EqualTo(a), "the order does not matter");
			Assert.That(PlaceAnywhereCA.ProviderSignature(new uint[] { 7, 12 }), Is.Not.EqualTo(a), "one left");
			Assert.That(PlaceAnywhereCA.ProviderSignature(new uint[] { 7, 12, 40, 41 }), Is.Not.EqualTo(a), "one appeared");
			Assert.That(PlaceAnywhereCA.ProviderSignature(new uint[] { 7, 12, 41 }), Is.Not.EqualTo(a), "one replaced");
			Assert.That(PlaceAnywhereCA.ProviderSignature(Array.Empty<uint>()), Is.Not.EqualTo(PlaceAnywhereCA.ProviderSignature(new uint[] { 0 })), "empty is not one actor");
		}

		[Test]
		public void AFinishedPassRunsAgainOnlyWhenTheProviderSetChangedAndAtMostThreeTimes()
		{
			Assert.That(PlaceAnywhereCA.PassMustRestart(true, 5, 5, 0), Is.False, "A2: the same set: the verdict stands");
			Assert.That(PlaceAnywhereCA.PassMustRestart(true, 5, 6, 0), Is.True);
			Assert.That(PlaceAnywhereCA.PassMustRestart(true, 5, 6, PlaceAnywhereCA.MaxProviderRestarts - 1), Is.True);
			Assert.That(PlaceAnywhereCA.PassMustRestart(true, 5, 6, PlaceAnywhereCA.MaxProviderRestarts), Is.False, "bounded: a churning base cannot keep a READY building forever");
			Assert.That(PlaceAnywhereCA.PassMustRestart(false, 5, 6, 0), Is.False, "row off = a finished pass is final");
			Assert.That(PlaceAnywhereCA.MaxProviderRestarts, Is.EqualTo(3));
		}

		[Test]
		public void TheRowIsOffInCodeArmedInTheGenericYamlAndGatedByPlaceAnywhere()
		{
			Assert.That(AblationIds.PlaceAnywhere02, Is.EqualTo("place_anywhere_02"));
			Assert.That(new BaseBuilderBotModuleCAInfo().PlaceAnywhereFullDomain, Is.False, "off in code");
			var a = Anywhere();
			Assert.That(a, Does.Contain("bool PlaceAnywhere02On => PlaceAnywhereOn && baseBuilder.PlaceAnywhereFullDomainArmed && !ablatePlaceAnywhere02.Off(player, AblationIds.PlaceAnywhere02);"));
			var module = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(module, Does.Contain("public bool PlaceAnywhereFullDomainArmed => Info.PlaceAnywhereFullDomain && switchesActive;"));
			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml, Does.Contain("\t\tPlaceAnywhere: true\n\t\t# PLACE-ANYWHERE-02 (row place_anywhere_02)"), "armed next to PLACE-ANYWHERE-01");
			Assert.That(yaml.Split("\t\tPlaceAnywhereFullDomain: true\n").Length - 1, Is.EqualTo(1));
		}

		[Test]
		public void TheSearchReadsOnlyOwnAndVisibleAlliedProvidersAndKeepsTheEngineLegality()
		{
			var a = Anywhere();

			// The engine's test still decides every cell (PLACE-ANYWHERE-01 pins it too).
			Assert.That(a, Does.Contain("world.CanPlaceBuilding(cell, actorInfo, bi, null)"));
			Assert.That(a, Does.Contain("bi.IsCloseEnoughToBase(world, player, actorInfo, producer, cell)"));

			// Row off or the lobby option off: the own list, as before. Allied providers only with the option, an ally, and in view (the fog rule).
			Assert.That(a, Does.Contain("if (!PlaceAnywhere02On || !(world.WorldActor.TraitOrDefault<MapBuildRadius>()?.AllyBuildRadiusEnabled ?? false))\n\t\t\t\treturn list;"));
			Assert.That(a, Does.Contain("a.Owner.RelationshipWith(player) == PlayerRelationship.Ally"));
			Assert.That(a, Does.Contain("a.CanBeViewedByPlayer(player)"));

			// A1 and A2 are wired through the pure rules.
			Assert.That(a, Does.Contain("if ((placeGapFragile && placeGapPhase == 1) || PlaceAnywhereCA.NeedsMapRect(PlaceAnywhere02On, rba != null))"));
			Assert.That(a, Does.Contain("if (step.Complete && step.Found == null && PlaceAnywhereCA.PassMustRestart(PlaceAnywhere02On, placeAnywhereSignature,"));
			Assert.That(a, Does.Contain("placeAnywhereRestarts++;\n\t\t\t\tplaceAnywhereRects = null;"));
		}

		[Test]
		public void PlugsAndADeferringLawRefineryStayOutsideTheSearchOnPurpose()
		{
			// Scope (Sonnet review of b733c831c): PLACE-ANYWHERE-02 widens the DOMAIN of the search; it does not widen WHICH items are searched. A plug and a deferring law refinery
			// keep their own placement paths and protection rules, so the PLACE-ANYWHERE-01 guard is unchanged and the old cancel gate stands for them (no search ran).
			Assert.That(Queue(), Does.Contain("if (location == null && (PlaceAnywhereOn || FragileRearHandles(currentBuilding)) && !refineryDefers && plugInfo == null)"));
			Assert.That(PlaceAnywhereCA.MayCancel(true, false, false, false), Is.True, "no search ran = the old gate, with or without this row");
			Assert.That(Anywhere(), Does.Contain("Not in scope: a plug and a deferring law refinery are not searched (their own paths and protection rules stand)."));
		}
	}
}
