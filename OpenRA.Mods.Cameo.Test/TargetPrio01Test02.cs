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
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.CA.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// TARGET-PRIO TP-1 (design TARGET_PRIO_01..05, 05 = 9339f077): the pure class table, reach set and filter.
	// No call site reads them yet, so this step changes no behaviour. Test numbers are the design's.
	[TestFixture]
	public sealed class TargetPrio01Test02
	{
		static readonly BitSet<TargetableType> Ground = new("Ground");
		static readonly BitSet<TargetableType> Air = new("Air");

		const uint Harvester = 1, Tank = 2, Plant = 3, Turret = 4, Shed = 5, FarTank = 6;

		static TargetPrioCandidate C(uint id, TargetClass c, bool inRange = true, long distSq = 0) => new(id, c, inRange, distSq);

		static uint[] Kept(TargetOwnRole role, bool enabled, bool roleExceptions, params TargetPrioCandidate[] candidates)
		{
			var kept = new List<TargetPrioCandidate>();
			TargetPrioFilter.Keep(role, candidates, kept, enabled, roleExceptions);
			return kept.Select(k => k.Id).ToArray();
		}

		static uint[] Kept(TargetOwnRole role, params TargetPrioCandidate[] candidates) => Kept(role, true, true, candidates);

		// 1. A harvester at 3 cells and a tank at 8 cells, both in range: the tank.
		[Test]
		public void LineSquadTakesTheTankBeforeTheNearerHarvester()
		{
			Assert.That(Kept(TargetOwnRole.Line, C(Harvester, TargetClass.Other, true, 9), C(Tank, TargetClass.Combat, true, 64)), Is.EqualTo(new[] { Tank }));
		}

		[Test]
		public void LineSquadTakesCombatAndDefenceTogether()
		{
			Assert.That(Kept(TargetOwnRole.Line, C(Plant, TargetClass.HighValue), C(Tank, TargetClass.Combat), C(Turret, TargetClass.Defence)), Is.EqualTo(new[] { Tank, Turret }));
		}

		// 2. No Combat or Defence in range: HighValue, then Other; never empty while candidates exist.
		[Test]
		public void WithoutCombatInRangeTheOrderIsHighValueThenOtherThenTheRest()
		{
			var far = C(FarTank, TargetClass.Combat, false);
			Assert.That(Kept(TargetOwnRole.Line, far, C(Shed, TargetClass.Other), C(Plant, TargetClass.HighValue)), Is.EqualTo(new[] { Plant }));
			Assert.That(Kept(TargetOwnRole.Line, far, C(Shed, TargetClass.Other)), Is.EqualTo(new[] { Shed }));
			Assert.That(Kept(TargetOwnRole.Line, far), Is.EqualTo(new[] { FarTank }));
			Assert.That(Kept(TargetOwnRole.Line), Is.Empty);
		}

		// 3. Artillery: a defence before a nearer tank; with no defence, the tank.
		[Test]
		public void ArtilleryTakesTheDefenceThenTheTank()
		{
			Assert.That(Kept(TargetOwnRole.Artillery, C(Tank, TargetClass.Combat, true, 1), C(Turret, TargetClass.Defence, true, 100)), Is.EqualTo(new[] { Turret }));
			Assert.That(Kept(TargetOwnRole.Artillery, C(Tank, TargetClass.Combat), C(Plant, TargetClass.HighValue)), Is.EqualTo(new[] { Tank }));
		}

		// 4, 23, 24, 25. Bomber: HighValue, then Defence, then Combat, then Other. The call site draws once inside the kept group.
		[Test]
		public void BomberOrderIsHighValueDefenceCombatOther()
		{
			Assert.That(Kept(TargetOwnRole.Bomber, C(Tank, TargetClass.Combat), C(Plant, TargetClass.HighValue), C(Turret, TargetClass.Defence)), Is.EqualTo(new[] { Plant }));
			Assert.That(Kept(TargetOwnRole.Bomber, C(Tank, TargetClass.Combat), C(Turret, TargetClass.Defence)), Is.EqualTo(new[] { Turret }));
			Assert.That(Kept(TargetOwnRole.Bomber, C(Harvester, TargetClass.Other), C(Tank, TargetClass.Combat)), Is.EqualTo(new[] { Tank }));
			Assert.That(Kept(TargetOwnRole.Bomber, C(Plant, TargetClass.HighValue, false)), Is.EqualTo(new[] { Plant }), "the bomber order has no range test");
		}

		// 5. The filter only drops: every kept candidate was offered, for every role and every mix.
		[Test]
		public void TheFilterNeverAddsACandidate()
		{
			var classes = (TargetClass[])Enum.GetValues(typeof(TargetClass));
			var all = new List<TargetPrioCandidate>();
			uint id = 10;
			foreach (var c in classes)
			{
				all.Add(C(id++, c, true));
				all.Add(C(id++, c, false));
			}

			foreach (TargetOwnRole role in Enum.GetValues(typeof(TargetOwnRole)))
				for (var mask = 0; mask < 1 << all.Count; mask++)
				{
					var offered = all.Where((_, i) => (mask & (1 << i)) != 0).ToArray();
					var kept = Kept(role, offered);
					Assert.That(kept, Is.SubsetOf(offered.Select(o => o.Id)));
					Assert.That(kept.Length > 0, Is.EqualTo(offered.Length > 0), "never empty while candidates exist");
				}
		}

		// 7 and 26. Row off = the offered list, same order. Role-exception row off = the Line order.
		[Test]
		public void SwitchesOffGiveTheOfferedListAndTheLineOrder()
		{
			var offered = new[] { C(Harvester, TargetClass.Other), C(Tank, TargetClass.Combat), C(Plant, TargetClass.HighValue) };
			foreach (TargetOwnRole role in Enum.GetValues(typeof(TargetOwnRole)))
				Assert.That(Kept(role, false, true, offered), Is.EqualTo(new[] { Harvester, Tank, Plant }));

			Assert.That(Kept(TargetOwnRole.Bomber, true, false, offered), Is.EqualTo(Kept(TargetOwnRole.Line, offered)));
			Assert.That(Kept(TargetOwnRole.Artillery, true, false, offered), Is.EqualTo(Kept(TargetOwnRole.Line, offered)));
			Assert.That(TargetPrioFilter.OrderFor(TargetOwnRole.Line), Is.SameAs(TargetPrioFilter.LineOrder));
		}

		// 10. The class is per (enemy type, reach set): an anti-air shooter is Combat only for a squad with an aircraft.
		[Test]
		public void AntiAirIsCombatOnlyForASquadItCanHit()
		{
			var antiAir = new[] { Air };
			var groundSquad = TargetPrioReach.Union([Ground, Ground]);
			var mixedSquad = TargetPrioReach.Union([Ground, Air]);

			Assert.That(TargetPrioReach.CanHit(antiAir, groundSquad), Is.False);
			Assert.That(TargetPrioReach.CanHit(antiAir, mixedSquad), Is.True);
			Assert.That(TargetPrioReach.CanHit([], mixedSquad), Is.False);
			Assert.That(TargetPrioReach.CanHit(null, mixedSquad), Is.False);

			var calls = 0;
			var cache = new TargetPrioClassCache((type, reach) =>
			{
				calls++;
				return TargetPrioClass.Classify(false, TargetPrioReach.CanHit(antiAir, reach), false, false, false);
			});

			Assert.That(cache.Get("flak", groundSquad), Is.EqualTo(TargetClass.Other));
			Assert.That(cache.Get("flak", mixedSquad), Is.EqualTo(TargetClass.Combat));
			Assert.That(cache.Get("flak", TargetPrioReach.Union([Air, Ground])), Is.EqualTo(TargetClass.Combat));
			Assert.That(calls, Is.EqualTo(2), "one computation per (type, reach set)");
			Assert.That(cache.Count, Is.EqualTo(2));
		}

		// 11. 30 harvesters nearer than 2 tanks: both tanks stay, because the cap comes after the classes.
		[Test]
		public void TheCapIsPerGroupAfterClassification()
		{
			var offered = new List<TargetPrioCandidate>();
			for (uint i = 0; i < 30; i++)
				offered.Add(C(100 + i, TargetClass.Other, true, i));

			offered.Add(C(Tank, TargetClass.Combat, true, 500));
			offered.Add(C(FarTank, TargetClass.Combat, true, 600));

			var kept = new List<TargetPrioCandidate>();
			TargetPrioFilter.Keep(TargetOwnRole.Line, offered, kept);
			TargetPrioFilter.Cap(kept);
			Assert.That(kept.Select(k => k.Id), Is.EqualTo(new[] { Tank, FarTank }));

			TargetPrioFilter.Keep(TargetOwnRole.Line, offered.Take(30).ToList(), kept);
			TargetPrioFilter.Cap(kept);
			Assert.That(kept.Count, Is.EqualTo(TargetPrioFilter.GroupCap));
			Assert.That(kept.Select(k => k.Id), Is.EqualTo(Enumerable.Range(100, 24).Select(i => (uint)i)), "nearest first");
		}

		// 13. A frozen or remembered actor is never in an in-range group.
		[Test]
		public void AFrozenActorIsNeverInEngagementRange()
		{
			Assert.That(TargetPrioFilter.InEngagementRange(true, 100, 10), Is.True);
			Assert.That(TargetPrioFilter.InEngagementRange(true, 101, 10), Is.False);
			Assert.That(TargetPrioFilter.InEngagementRange(false, 0, 10), Is.False);
			Assert.That(Kept(TargetOwnRole.Line, C(Tank, TargetClass.Combat, false), C(Plant, TargetClass.HighValue)), Is.EqualTo(new[] { Plant }));
		}

		// 27, 28, 32 and the class table of 04 E2 with 05 E2 C1.
		[Test]
		public void TheClassTable()
		{
			var production = new HashSet<string> { BotTargetTags.Production };
			var radar = new HashSet<string>();
			Assert.That(TargetPrioClass.HasAnyTag(production, TargetPrioClass.HighValueTags), Is.True);
			Assert.That(TargetPrioClass.HasAnyTag(radar, TargetPrioClass.HighValueTags), Is.False);
			Assert.That(TargetPrioClass.HasAnyTag(null, TargetPrioClass.HighValueTags), Is.False);
			Assert.That(TargetPrioClass.HighValueTags, Is.EquivalentTo(new[] { "superweapon", "conyard", "production", "refinery", "power" }));

			// 27: a tagged building is HighValue whatever the by-name list says (the list is not an input).
			Assert.That(TargetPrioClass.Classify(true, false, false, true, false), Is.EqualTo(TargetClass.HighValue));

			// 28: a listed building without a tag (radar, tech) is Other for the filter.
			Assert.That(TargetPrioClass.Classify(true, false, false, false, false), Is.EqualTo(TargetClass.Other));

			// 32: a mobile actor with the production tag is not HighValue.
			Assert.That(TargetPrioClass.Classify(false, false, false, true, false), Is.EqualTo(TargetClass.Other));
			Assert.That(TargetPrioClass.Classify(false, true, false, true, false), Is.EqualTo(TargetClass.Combat));

			Assert.That(TargetPrioClass.Classify(true, true, false, false, false), Is.EqualTo(TargetClass.Defence), "armed building");
			Assert.That(TargetPrioClass.Classify(true, true, false, true, true), Is.EqualTo(TargetClass.Defence), "an armed high-value building shoots back");
			Assert.That(TargetPrioClass.Classify(true, false, false, true, true), Is.EqualTo(TargetClass.HighValue), "high-value with a weapon that cannot hit this squad");
			Assert.That(TargetPrioClass.Classify(true, false, false, false, true), Is.EqualTo(TargetClass.Defence), "defence tag, cannot hit this squad");
			Assert.That(TargetPrioClass.Classify(false, false, false, false, true), Is.EqualTo(TargetClass.Defence), "defence role");
			Assert.That(TargetPrioClass.Classify(false, true, false, false, false), Is.EqualTo(TargetClass.Combat));
			Assert.That(TargetPrioClass.Classify(false, true, true, false, false), Is.EqualTo(TargetClass.Other), "armed harvester or builder");
			Assert.That(TargetPrioClass.Classify(false, false, false, false, false), Is.EqualTo(TargetClass.Other));
		}

		[Test]
		public void OwnRoleComesFromTheProviderRoles()
		{
			Assert.That(TargetPrioClass.OwnRole(null), Is.EqualTo(TargetOwnRole.Line));
			Assert.That(TargetPrioClass.OwnRole(new HashSet<string> { "tank" }), Is.EqualTo(TargetOwnRole.Line));
			Assert.That(TargetPrioClass.OwnRole(new HashSet<string> { "artillery" }), Is.EqualTo(TargetOwnRole.Artillery));
			Assert.That(TargetPrioClass.OwnRole(new HashSet<string> { "bomber", "artillery" }), Is.EqualTo(TargetOwnRole.Bomber));
		}

		// 04 E2 and 05 E2 C2: the three report lists.
		[Test]
		public void TheReportListsTheDifferencesBetweenTheNameListAndTheTags()
		{
			var tagMap = new Dictionary<string, HashSet<string>>
			{
				["fact"] = [BotTargetTags.Conyard, BotTargetTags.Production],
				["powr"] = [BotTargetTags.Power],
				["mobilefactory"] = [BotTargetTags.Production],
				["gun"] = [BotTargetTags.Defence]
			};

			var buildings = new HashSet<string> { "fact", "powr", "gun", "dome" };
			List<string> listedWithoutTag = [], taggedNotListed = [], taggedNotBuilding = [];
			var tech = new HashSet<string> { "tech" };
			TargetPrioClass.Report(["fact", "dome", "tech"], tagMap, buildings.Contains, TargetPrioClass.HighValueTags, tech, listedWithoutTag, taggedNotListed, taggedNotBuilding);

			Assert.That(listedWithoutTag, Is.EqualTo(new[] { "dome" }));
			Assert.That(taggedNotListed, Is.EqualTo(new[] { "powr" }));

			listedWithoutTag.Clear();
			taggedNotListed.Clear();
			taggedNotBuilding.Clear();
			TargetPrioClass.Report(["fact"], tagMap, buildings.Contains, TargetPrioClass.HighValueTags, tech, listedWithoutTag, taggedNotListed, taggedNotBuilding);
			Assert.That(taggedNotListed, Is.EqualTo(new[] { "powr", "tech" }));
			Assert.That(taggedNotBuilding, Is.EqualTo(new[] { "mobilefactory" }));
		}

		// USER 2026-12-07: radar, communications and tech buildings are high-value, found by role.
		[Test]
		public void ATechBuildingGrantsAPrerequisiteSomethingAsksFor()
		{
			var required = new HashSet<string> { "radar", "techcenter" };
			Assert.That(TargetPrioRules.IsTechBuilding(true, false, ["dome", "radar"], required), Is.True);
			Assert.That(TargetPrioRules.IsTechBuilding(true, false, ["silo"], required), Is.False, "nothing asks for a silo");
			Assert.That(TargetPrioRules.IsTechBuilding(true, true, ["radar"], required), Is.False, "a factory or power plant keeps its own tag");
			Assert.That(TargetPrioRules.IsTechBuilding(false, false, ["radar"], required), Is.False, "buildings only");
			Assert.That(TargetPrioRules.IsTechBuilding(true, false, null, required), Is.False);
			Assert.That(TargetPrioRules.IsTechBuilding(true, false, [], required), Is.False);

			Assert.That(TargetPrioRules.RequiredName("radar"), Is.EqualTo("radar"));
			Assert.That(TargetPrioRules.RequiredName("~radar"), Is.EqualTo("radar"));
			Assert.That(TargetPrioRules.RequiredName("!radar"), Is.Null);
			Assert.That(TargetPrioRules.RequiredName(""), Is.Null);
		}

		// USER 2026-12-07: gunships target like ground units. Only artillery and bombers have their own order.
		[Test]
		public void EveryRoleButArtilleryAndBomberUsesTheLineOrder()
		{
			Assert.That(TargetPrioClass.OwnRole(new HashSet<string> { "gunship" }), Is.EqualTo(TargetOwnRole.Line));
			Assert.That(TargetPrioFilter.OrderFor(TargetPrioClass.OwnRole(new HashSet<string> { "gunship" })), Is.SameAs(TargetPrioFilter.LineOrder));
			Assert.That(Kept(TargetOwnRole.Line, C(Plant, TargetClass.HighValue), C(Tank, TargetClass.Combat), C(Turret, TargetClass.Defence)), Is.EqualTo(new[] { Tank, Turret }));
		}

		[Test]
		public void TheFourRowsAreRegistered()
		{
			var ids = AblationSpec.RegistryIds();
			Assert.That(ids, Does.Contain("tp_combat_first"));
			Assert.That(ids, Does.Contain("tp_role_exceptions"));
			Assert.That(ids, Does.Contain("tp_edps_kernel"));
			Assert.That(ids, Does.Contain("tp_focus_all_squads"));
			Assert.That(ids, Does.Contain("tp_alloc"), "TARGET-PRIO stage 2 S1 adds the allocator row");
			foreach (var id in new[] { "tp_focus_guerrilla", "tp_focus_harass", "tp_focus_stealth", "tp_focus_protection" })
				Assert.That(ids, Does.Contain(id), "TARGET-PRIO S1b: one row per squad type");

			// TP-2 S1c adds tp_alloc_subset, S2 (f) adds tp_quota_fair, S2-LEDGER adds tp_ledger, FOCUS-FIRE P0 B adds tp_secondary.
			foreach (var id in new[] { "tp_alloc_subset", "tp_quota_fair", "tp_ledger", "tp_secondary" })
				Assert.That(ids, Does.Contain(id), "TARGET-PRIO TP-2: S1c, S2 (f) and S2-LEDGER rows");

			// 6f60f405 adds tp_lethal_first_02.
			// fc8fe4e8 adds tp_pursuit_risk_02.
			Assert.That(ids.Count(i => i.StartsWith("tp_", StringComparison.Ordinal)), Is.EqualTo(15));
		}
	}
}
