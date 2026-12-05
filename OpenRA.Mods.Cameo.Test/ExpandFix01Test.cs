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

		// ---- revalidation of allied assets (Terra 1, fog / destruction / capture / alliance) ----

		[Test]
		public void AnAlliedAssetCountsOnlyWhileAliveInTheWorldAlliedAndVisible()
		{
			Assert.That(Policy.AlliedAssetCounts(false, true, false, true, true), Is.True);
			Assert.That(Policy.AlliedAssetCounts(true, true, false, true, true), Is.False, "destroyed");
			Assert.That(Policy.AlliedAssetCounts(false, false, false, true, true), Is.False, "left the world");
			Assert.That(Policy.AlliedAssetCounts(false, true, true, true, true), Is.False, "ours is not an allied asset (captured by us)");
			Assert.That(Policy.AlliedAssetCounts(false, true, false, false, true), Is.False, "captured by an enemy, or the alliance ended");
			Assert.That(Policy.AlliedAssetCounts(false, true, false, true, false), Is.False, "no longer visible");
		}

		// ---- the allied asset index (USER ruling 12-05: no per-tick world walk, no per-tick ally re-check) ----

		static (uint Id, string Item)[] Ids(AssetIndex<string, string> index, IndexedAssetKind kind) => System.Linq.Enumerable.ToArray(index.Of(kind));

		[Test]
		public void TheIndexKeepsOnlyActorsOfAnIndexedKindAndListsThemInIdOrder()
		{
			var index = new AssetIndex<string, string>();
			Assert.That(index.Add(30, "ally", "yard", IndexedAssetKind.Provider), Is.True);
			Assert.That(index.Add(10, "ally", "refinery", IndexedAssetKind.Refinery), Is.True);
			Assert.That(index.Add(20, "me", "mcv", IndexedAssetKind.Transformer), Is.True);
			Assert.That(index.Add(40, "ally", "tank", IndexedAssetKind.None), Is.False, "an actor of no indexed kind is not stored");
			Assert.That(index.Count, Is.EqualTo(3));
			Assert.That(Ids(index, IndexedAssetKind.Provider), Is.EqualTo(new[] { ((uint)30, "yard") }));
			Assert.That(Ids(index, IndexedAssetKind.Provider | IndexedAssetKind.Refinery), Is.EqualTo(new[] { ((uint)10, "refinery"), ((uint)30, "yard") }), "id order, whatever the insertion order");
		}

		[Test]
		public void AnActorWithSeveralKindsIsListedUnderEachAndReplacedOnAReAdd()
		{
			var index = new AssetIndex<string, string>();
			index.Add(5, "ally", "depot", IndexedAssetKind.Provider | IndexedAssetKind.Refinery);
			Assert.That(Ids(index, IndexedAssetKind.Provider), Has.Length.EqualTo(1));
			Assert.That(Ids(index, IndexedAssetKind.Refinery), Has.Length.EqualTo(1));
			Assert.That(Ids(index, IndexedAssetKind.Transformer), Is.Empty);
			index.Add(5, "ally", "depot2", IndexedAssetKind.Refinery);
			Assert.That(index.Count, Is.EqualTo(1), "one entry per actor");
			Assert.That(Ids(index, IndexedAssetKind.Provider), Is.Empty);
			Assert.That(Ids(index, IndexedAssetKind.Refinery), Is.EqualTo(new[] { ((uint)5, "depot2") }));
		}

		[Test]
		public void ARemovalDropsTheEntryAndAnUnknownIdIsHarmless()
		{
			var index = new AssetIndex<string, string>();
			index.Add(1, "ally", "a", IndexedAssetKind.Provider);
			index.Add(2, "ally", "b", IndexedAssetKind.Provider);
			Assert.That(index.Remove(1), Is.True);
			Assert.That(index.Remove(1), Is.False);
			Assert.That(index.Remove(99), Is.False);
			Assert.That(Ids(index, IndexedAssetKind.Provider), Is.EqualTo(new[] { ((uint)2, "b") }));
			index.Clear();
			Assert.That(index.Count, Is.EqualTo(0));
		}

		[Test]
		public void WhenAnAllianceEndsThePruneDropsThatPlayersEntriesAndKeepsTheOthers()
		{
			// Backstab: the survivors of the last team stop being allies of each other; their entries leave the index without any walk.
			var index = new AssetIndex<string, string>();
			index.Add(1, "me", "my mcv", IndexedAssetKind.Transformer);
			index.Add(2, "ally1", "yard1", IndexedAssetKind.Provider);
			index.Add(3, "ally2", "yard2", IndexedAssetKind.Provider);
			index.Add(4, "ally1", "refinery1", IndexedAssetKind.Refinery);
			var allies = new System.Collections.Generic.HashSet<string> { "ally2" };
			var dropped = index.Prune(owner => owner == "me" || allies.Contains(owner));
			Assert.That(dropped, Is.EqualTo(2));
			Assert.That(Ids(index, IndexedAssetKind.Provider), Is.EqualTo(new[] { ((uint)3, "yard2") }));
			Assert.That(Ids(index, IndexedAssetKind.Refinery), Is.Empty);
			Assert.That(Ids(index, IndexedAssetKind.Transformer), Has.Length.EqualTo(1), "our own entries stay");
			Assert.That(index.Prune(owner => true), Is.EqualTo(0), "nothing to drop");
		}

		[Test]
		public void TheIndexReplacesEveryPerTickWalkAndEveryAllyRecheck()
		{
			var fix = Fix();
			Assert.That(fix, Does.Not.Contain("ScanAlliedAssets"));
			Assert.That(fix, Does.Not.Contain("ScanPhysicalMcvs"));
			Assert.That(fix, Does.Not.Contain("Budget"), "no partial scan, no budget: the index is complete by construction");
			Assert.That(fix, Does.Not.Contain("RelationshipWith(player) == PlayerRelationship.Ally;\n\t\t\treturn"), "no per-read ally test");

			// The only world walks are the seeding walk (once, at the first bot tick) and the reseed after a NEW ally appears.
			Assert.That(System.Text.RegularExpressions.Regex.Matches(fix, "world\\.ActorsHavingTrait<").Count, Is.EqualTo(3), "the three populations of the one seeding walk");
			var seed = fix.Substring(fix.IndexOf("void SeedAssetIndex()", StringComparison.Ordinal));
			seed = seed.Substring(0, seed.IndexOf("bool EnsureAssetIndex()", StringComparison.Ordinal));
			Assert.That(System.Text.RegularExpressions.Regex.Matches(seed, "world\\.ActorsHavingTrait<").Count, Is.EqualTo(3));

			// Built once, kept from the world's add and remove events, updated by the one alliance-change notification.
			Assert.That(fix, Does.Contain("world.ActorAdded += AssetAdded;"));
			Assert.That(fix, Does.Contain("world.ActorRemoved += AssetRemoved;"));
			Assert.That(fix, Does.Contain("world.ActorAdded -= AssetAdded;"), "unhooked when the trait is disposed");
			Assert.That(fix, Does.Contain("void INotifyAlliancesChanged.AlliancesChanged()"));
			Assert.That(fix, Does.Contain("assetIndex.Prune(owner => owner == player || now.Contains(owner));"));
			Assert.That(Planner(), Does.Contain("OpenRA.Mods.CA.Traits.IBotDecisionSource, INotifyActorDisposing, INotifyAlliancesChanged"));
			Assert.That(Planner(), Does.Contain("HookAssetIndex(info);"));
			Assert.That(Planner(), Does.Contain("// EXPAND-FIX-01: the one seeding walk of the allied asset index, at the game's first bot tick (ticks 0-10 are outside the spike gates).\n\t\t\tEnsureAssetIndex();"));

			// Only a planner with an armed row that reads the index hooks it.
			var hook = fix.Substring(fix.IndexOf("void HookAssetIndex(", StringComparison.Ordinal));
			Assert.That(hook, Does.Contain("info.McvAllyAccess || info.McvAllyExclusion || info.McvLeasePublish || info.McvFallbackGuard || info.CrawlAllyAnchor"));

			// The older crawl_ally_anchor reader (the cap and the target choice) uses the index too: no world walk left in the planner for allied yards.
			var anchors = Planner().Substring(Planner().IndexOf("IReadOnlyList<CPos> CrawlAnchorCells()", StringComparison.Ordinal));
			anchors = anchors.Substring(0, anchors.IndexOf("/// <summary>", StringComparison.Ordinal));
			Assert.That(anchors, Does.Contain("ReadAlliedAssets(out var allied, out _);"));
			Assert.That(anchors, Does.Not.Contain("ActorsHavingTrait"));
		}

		[Test]
		public void BackstabRaisesTheAllianceChangeOnceAfterTheMasksChange()
		{
			var backstab = Source("mods/Cameo/Traits/World/BackstabGameMode.cs");
			Assert.That(backstab, Does.Contain("public interface INotifyAlliancesChanged"));
			var trigger = backstab.Substring(backstab.IndexOf("void TriggerBackstab(", StringComparison.Ordinal));
			var masks = trigger.IndexOf("p1.AlliedPlayersMask = p1.AlliedPlayersMask.Except(p2.PlayerMask);", StringComparison.Ordinal);
			var notify = trigger.IndexOf("notify.AlliancesChanged();", StringComparison.Ordinal);
			Assert.That(masks, Is.GreaterThan(0));
			Assert.That(notify, Is.GreaterThan(masks), "the planners rebuild after the masks changed");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(backstab, "AlliancesChanged\\(\\)").Count, Is.EqualTo(2), "declared once, raised once");
		}

		[Test]
		public void AnAddedActorIsTestedForOwnershipBeforeItsTypeIsRead()
		{
			var fix = Fix();
			var index = fix.Substring(fix.IndexOf("void IndexAsset(Actor a)", StringComparison.Ordinal));
			index = index.Substring(0, index.IndexOf("HashSet<OpenRA.Player> ComputeAllyPlayers()", StringComparison.Ordinal));
			var owner = index.IndexOf("if (a.Owner != player && !allyPlayers.Contains(a.Owner))", StringComparison.Ordinal);
			var type = index.IndexOf("a.Info", StringComparison.Ordinal);
			Assert.That(owner, Is.GreaterThan(0));
			Assert.That(type, Is.GreaterThan(owner), "the type of an actor that is neither ours nor an ally's is never read");
		}

		[Test]
		public void VisibilityAndOwnershipAreCheckedBeforeAnyReadOfAnActorsType()
		{
			var fix = Fix();
			var yards = fix.Substring(fix.IndexOf("void ReadAlliedAssets(", StringComparison.Ordinal));
			Assert.That(yards.IndexOf("IsVisibleAlly(a) && constructionYardTypes.Contains(a.Info.Name)", StringComparison.Ordinal), Is.GreaterThan(0), "visibility first, then the type");
			var mcvs = fix.Substring(fix.IndexOf("List<(uint Id, CPos Cell)> ReadPhysicalMcvs()", StringComparison.Ordinal));
			mcvs = mcvs.Substring(0, mcvs.IndexOf("void ReleaseMcvLease(", StringComparison.Ordinal));
			var visibility = mcvs.IndexOf("expansionMcvSites.ContainsKey(id) : !IsVisibleAlly(a))", StringComparison.Ordinal);
			var type = mcvs.IndexOf("constructionMcvTypes.Contains(a.Info.Name)", StringComparison.Ordinal);
			Assert.That(visibility, Is.GreaterThan(0));
			Assert.That(type, Is.GreaterThan(visibility), "an enemy or hidden actor's type is never read");
		}

		[Test]
		public void TheHandOutReadsTheIndexNowNotThePerTickContext()
		{
			var fix = Fix();
			Assert.That(fix, Does.Contain("ReadAlliedAssets(out var yards, out var refineries);"), "the per-tick context is built on demand from the index");
			var publish = fix.Substring(fix.IndexOf("bool TryPublishLeaseClaim(", StringComparison.Ordinal));
			publish = publish.Substring(0, publish.IndexOf("void ReleaseLeaseClaim(", StringComparison.Ordinal));
			Assert.That(publish, Does.Contain("ReadPhysicalMcvs()"));
			Assert.That(publish, Does.Contain("ReadAlliedAssets(out var allyYards, out var allyRefineries);"));
			Assert.That(publish, Does.Not.Contain("ExpandContext()"));
		}

		[Test]
		public void EveryLeaseReleaseAlsoReleasesTheTeamClaim()
		{
			// One release path: the lease and its published claim go together (invalidation, abort, stall, holder gone).
			var all = Planner() + Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.McvSafe.cs");
			Assert.That(all.Split("mcvLeases.Release(").Length - 1, Is.EqualTo(0), "no direct release outside the helper");
			Assert.That(all.Split("ReleaseMcvLease(").Length - 1, Is.EqualTo(4), "invalidation, abort, holder gone, stall");
			var fix = Fix();
			Assert.That(fix, Does.Contain("void ReleaseMcvLease(uint actorId)\n\t\t{\n\t\t\tmcvLeases.Release(actorId);\n\t\t\tReleaseLeaseClaim(actorId);\n\t\t}"));
		}

		// The lease claim is derived state: it is neither saved nor restored (the lease book is not either).
		[Test]
		public void TheClaimStepKeepsAPublishedClaimDefersToAnotherClaimAndRebuildsALostOne()
		{
			Assert.That(Policy.NextLeaseClaimStep(true, true, true), Is.EqualTo(ExpansionPlannerBotModule.LeaseClaimStep.Keep), "published and still in the registry");
			Assert.That(Policy.NextLeaseClaimStep(true, false, false), Is.EqualTo(ExpansionPlannerBotModule.LeaseClaimStep.Publish), "the record says published but the registry lost the claim (a load): published again");
			Assert.That(Policy.NextLeaseClaimStep(false, false, false), Is.EqualTo(ExpansionPlannerBotModule.LeaseClaimStep.Publish), "no record, no claim: a first hand-out");
			Assert.That(Policy.NextLeaseClaimStep(false, false, true), Is.EqualTo(ExpansionPlannerBotModule.LeaseClaimStep.ForeignHolds), "another claim of ours sits on the site: not ours to replace");
			Assert.That(Policy.NextLeaseClaimStep(true, false, true), Is.EqualTo(ExpansionPlannerBotModule.LeaseClaimStep.ForeignHolds));
			Assert.That(Policy.NextLeaseClaimStep(false, true, true), Is.EqualTo(ExpansionPlannerBotModule.LeaseClaimStep.Publish), "the claim is ours and bound to this MCV but the record is gone: restored");
		}

		// A travelling MCV, a save and a load in the middle, then a competing decision: the real functions in the order the planners run them, over a registry kept as a dictionary.
		[Test]
		public void ATravellingClaimLostInASaveIsPublishedAgainByTheHandOutBeforeAnAllyDecidesOnTheSite()
		{
			var registry = new System.Collections.Generic.Dictionary<(string Owner, CPos Site), (uint ActorId, bool Lease)>();
			var record = new System.Collections.Generic.Dictionary<uint, CPos>();
			var site = new CPos(60, 40);

			// One hand-out of planner A for its MCV 7, exactly as TryPublishLeaseClaim steps it.
			void HandOut(uint mcv)
			{
				var recordMatches = record.TryGetValue(mcv, out var held) && held == site;
				var present = registry.TryGetValue(("A", site), out var existing);
				var step = Policy.NextLeaseClaimStep(recordMatches, present && existing.Lease && existing.ActorId == mcv, present);
				if (step == ExpansionPlannerBotModule.LeaseClaimStep.Keep)
					return;

				record.Remove(mcv);
				if (step == ExpansionPlannerBotModule.LeaseClaimStep.ForeignHolds)
					return;

				registry[("A", site)] = (mcv, true);
				record[mcv] = site;
			}

			// What planner B's decision reads: A's claims bound to a live MCV of A (claims of an ally that the 1.1.x registry holds), then the site test.
			bool BWouldTakeTheSite(CPos field)
			{
				var centers = new System.Collections.Generic.List<CPos>();
				foreach (var (key, claim) in registry)
					if (key.Owner == "A" && Policy.AlliedClaimCounts(true, true, 0, 0) && claim.ActorId != 0)
						centers.Add(key.Site);

				return !ExpansionPlannerBotModule.TakenByMcvSite(field, centers, 20);
			}

			HandOut(7);
			Assert.That(registry, Has.Count.EqualTo(1));
			Assert.That(BWouldTakeTheSite(new CPos(62, 41)), Is.False, "while A holds the site, B is refused it");

			// The save: derived lease claims are not written; the load starts a fresh planner (empty record).
			foreach (var key in new System.Collections.Generic.List<(string Owner, CPos Site)>(registry.Keys))
				if (registry[key].Lease)
					registry.Remove(key);

			record.Clear();
			Assert.That(BWouldTakeTheSite(new CPos(62, 41)), Is.True, "the window the rebuild closes: with the claim gone, B would take the site");

			// A's next hand-out for the MCV republishes the claim; from then on B is refused again.
			HandOut(7);
			Assert.That(registry, Has.Count.EqualTo(1));
			Assert.That(BWouldTakeTheSite(new CPos(62, 41)), Is.False, "the rebuilt claim refuses B");

			// A claim the registry loses while the record still says published (the registry's own cleanup) is rebuilt as well.
			registry.Clear();
			HandOut(7);
			Assert.That(registry, Has.Count.EqualTo(1), "the stale record does not stop the rebuild");

			// And it is derived: the save drops it (pinned in the save writer), the planner never restores it.
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.TeamExpand.cs"),
				Does.Contain("var claims = registry.Claims.Where(kv => kv.Key.Owner == player && !kv.Value.Lease)"));
		}

		[Test]
		public void TheHandOutReadsTheRegistryEachTimeNotJustItsOwnRecord()
		{
			var fix = Fix();
			var publish = fix.Substring(fix.IndexOf("bool TryPublishLeaseClaim(", StringComparison.Ordinal));
			publish = publish.Substring(0, publish.IndexOf("void ReleaseLeaseClaim(", StringComparison.Ordinal));
			Assert.That(publish, Does.Contain("var present = registry.Claims.TryGetValue((player, site), out var existing);"));
			Assert.That(publish, Does.Contain("ExpandFixPolicy.NextLeaseClaimStep(recordMatches, present && existing.Lease && existing.ActorId == mcv.ActorID, present)"));
			Assert.That(publish, Does.Not.Contain("if (leaseClaimSites.TryGetValue(mcv.ActorID, out var held) && held == site)\n\t\t\t\treturn true;"), "the record alone no longer short-circuits");
			Assert.That(Planner(), Does.Contain("return safe != null ? McvSafeFallback(safe, mcv) : null;"));
		}

		[Test]
		public void AnUnboundAlliedClaimReservesItsSiteOnlyUntilItExpires()
		{
			Assert.That(Policy.AlliedClaimCounts(false, false, 1000, 999), Is.True, "unbound and live");
			Assert.That(Policy.AlliedClaimCounts(false, false, 1000, 1000), Is.False, "unbound and expired");
			Assert.That(Policy.AlliedClaimCounts(true, true, 0, 99999), Is.True, "bound to a live MCV of its owner: its expiry tick is not read");
			Assert.That(Policy.AlliedClaimCounts(true, false, 99999, 0), Is.False, "bound to a dead or foreign MCV");
		}

		// ---- F3: grant-time actor-bound claims in the team registry ----

		[Test]
		public void ALeaseClaimLivesWhileItsMcvIsLiveAndHoldsItsLease()
		{
			Assert.That(Policy.LeaseClaimLives(true, true, true), Is.True);
			Assert.That(Policy.LeaseClaimLives(false, true, true), Is.False, "the MCV died, deployed or changed owner");
			Assert.That(Policy.LeaseClaimLives(true, true, false), Is.False, "the lease was released or stalled");
			Assert.That(Policy.LeaseClaimLives(true, false, false), Is.True, "no lease book (FieldCoverage off): the live MCV is the whole lifecycle");
		}

		[Test]
		public void AMcvStandingNearASiteTakesItWithinTheReservationRadiusOnly()
		{
			var site = new CPos(50, 50);
			Assert.That(ExpansionPlannerBotModule.TakenByMcvSite(site, new[] { new CPos(50, 60) }, 10), Is.True);
			Assert.That(ExpansionPlannerBotModule.TakenByMcvSite(site, new[] { new CPos(50, 61) }, 10), Is.False);
			Assert.That(ExpansionPlannerBotModule.TakenByMcvSite(site, new CPos[0], 10), Is.False);
		}

		[Test]
		public void F3PublishesAtTheGrantAfterRevalidatingAndSweepsEveryReplan()
		{
			var planner = Planner();
			var publish = planner.IndexOf("if (!TryPublishLeaseClaim(mcv, s.Center))", StringComparison.Ordinal);
			var grant = planner.IndexOf("mcvLeases.Grant(mcv.ActorID, s.Index, s.Center, mcv.Location, tick);", StringComparison.Ordinal);
			Assert.That(publish, Is.GreaterThan(0));
			Assert.That(publish, Is.LessThan(grant), "the claim is published in the same step as, and before, the grant");
			Assert.That(planner, Does.Contain("rejected.Add(s.Index);\n\t\t\t\t\tcontinue;\n\t\t\t\t}\n\n\t\t\t\tif (Info.FieldCoverage)"), "a refused hand-out takes the next field");
			Assert.That(planner, Does.Contain("ownYardCells = yardCells;\n\n\t\t\t// EXPAND-FIX-01 F3"));
			Assert.That(planner, Does.Contain("SweepLeaseClaims();"));
			var fix = Fix();
			Assert.That(fix, Does.Contain("if (coveredByAlly || TakenByMcvSite(site, taken, radius))"), "revalidated against the allied claims, the allied yards and refineries and the MCVs standing near");
			Assert.That(fix, Does.Contain("registry.Claims[(player, site)] = new ExpansionClaim(player, world.WorldTick, mcv.ActorID, 0, Lease: true);"));
			Assert.That(fix, Does.Contain("claim.Player != key.Owner"), "ownership is filtered before any actor lookup");
			Assert.That(fix, Does.Not.Contain("ConditionalWeakTable"), "no private board: the claims are the registry's");
		}

		[Test]
		public void ALeaseClaimIsDerivedStateNeverSavedNorCountedNorReconciledAway()
		{
			var team = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.TeamExpand.cs");
			Assert.That(team, Does.Contain("bool Lease = false);"));
			Assert.That(team, Does.Contain("var claims = registry.Claims.Where(kv => kv.Key.Owner == player && !kv.Value.Lease)"), "not saved");
			Assert.That(team, Does.Contain("Claims.Values.Count(c => c.Player == bid.Player && !c.Lease)"), "not counted against a bid limit");
			Assert.That(team, Does.Contain("kv.Value.ActorId.HasValue && !kv.Value.Lease).ToArray())"), "not removed by the team reconcile (the sweep owns it)");
		}

		[Test]
		public void TheTeamClaimEarlyReturnIsAlreadyPublishedByItsOwnBoundClaim()
		{
			var planner = Planner();
			Assert.That(planner, Does.Contain("EXPAND-FIX-01 F3: this early return is already published."));
			var team = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.TeamExpand.cs");
			Assert.That(team, Does.Contain("&& claim.ActorId == mcv.ActorID && !ConflictingAllyClaim(registry, site) && TeamExpandSiteLegal(mcv, site))\n\t\t\t\treturn site;"),
				"a tracked site is returned only with the MCV's own bound claim in the registry");
		}

		[Test]
		public void EverySiteCheckSharesTheAlliedClaimsAndThePhysicalMcvs()
		{
			var planner = Planner();
			Assert.That(planner, Does.Contain("centers.AddRange(AlliedReservationCenters());\n\t\t\t\tAddPhysicalMcvCenters(centers, exceptMcvId);"));
			Assert.That(planner, Does.Contain("bool LongMcvSiteAvailable(CPos center) => LongMcvCenterEligible(center) && !ActiveMcvSiteReserved(center);"),
				"the team-expansion proposal and replacement ask the same reservation list");
			Assert.That(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.TeamExpand.cs"), Does.Contain("ActiveMcvSiteReserved(site, mcv.ActorID)"));
		}

		// ---- F4: the base fallback ----

		[Test]
		public void TheBaseFallbackIsForAnMcvWithNoLeaseAndNoYardOrMcvAtTheBase()
		{
			Assert.That(Policy.FallbackAllowed(false, false, false, false), Is.True);
			Assert.That(Policy.FallbackAllowed(true, false, false, false), Is.False, "an MCV that holds a lease is already going somewhere");
			Assert.That(Policy.FallbackAllowed(false, true, false, false), Is.False, "an own yard stands at the base");
			Assert.That(Policy.FallbackAllowed(false, false, true, false), Is.False, "another own MCV is at the base");
		}

		[Test]
		public void AMcvOfAPlayerWithNoYardAnywhereIsTheLastYardRecoveryAndIsNeverRefused()
		{
			// Orchestrator ruling 12-05: no own yard = the MCV is the last-yard recovery, whatever else is true.
			foreach (var lease in new[] { false, true })
				foreach (var yardNear in new[] { false, true })
					foreach (var mcvNear in new[] { false, true })
						Assert.That(Policy.FallbackAllowed(lease, yardNear, mcvNear, true), Is.True, $"lease {lease}, yard near {yardNear}, mcv near {mcvNear}");

			var fix = Fix();
			Assert.That(fix, Does.Contain("var noYardAnywhere = ownYardCells.Count == 0;"));
			Assert.That(fix, Does.Contain("ExpandFixPolicy.FallbackAllowed(holdsLease, yardNear, mcvNear, noYardAnywhere)"));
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

			Assert.That(planner, Does.Not.Contain("McvLeasePublishTtlReplans"), "no periodic snapshot, so no TTL");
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
			Assert.That(fix, Does.Contain("var ally = allyPlayers != null && allyPlayers.Contains(a.Owner);\n\t\t\treturn ExpandFixPolicy.AlliedAssetCounts(false, true, false, ally, ally && a.CanBeViewedByPlayer(player));"),
				"visibility is only asked of an ally's actor, and the ally set is the one built at game start (no per-read relationship test)");
			Assert.That(fix, Does.Not.Contain("RelationshipWith(player) == PlayerRelationship.Ally;\n\t\t\treturn ExpandFixPolicy"), "no per-read relationship test");
		}

		// ---- F4: the downstream of a refused base fallback (Terra 4) ----

		[Test]
		public void ARefusedBaseFallbackReturnsNullAndTheCallersTakeThatAsNoPlannerOrder()
		{
			var planner = Planner();

			// McvSite: no field and no fallback = null; the engine's MCV manager stays the only owner of the MCV, the planner issues no order and keeps no lease.
			Assert.That(planner, Does.Contain("return safe != null ? McvSafeFallback(safe, mcv) : null;"));

			// The deploy-failure breaker's Base phase: a null fallback falls through to the field loop (the breaker never starves an MCV).
			Assert.That(planner, Does.Contain("McvSafeFallback(safe, mcv) is CPos baseCell)"));
			var breaker = planner.IndexOf("McvSafeFallback(safe, mcv) is CPos baseCell)", StringComparison.Ordinal);
			var loop = planner.IndexOf("for (var attempt = 0; attempt < (safe != null ? 3 : 2); attempt++)", StringComparison.Ordinal);
			Assert.That(breaker, Is.GreaterThan(0));
			Assert.That(loop, Is.GreaterThan(breaker), "the field loop runs after the base try");

			// The fallback itself returns null before any route, order, lease or handout record.
			var safe = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.McvSafe.cs");
			var guard = safe.IndexOf("if (McvFallbackGuardOn && !McvFallbackAllowed(mcv))", StringComparison.Ordinal);
			Assert.That(safe.Substring(guard, 90), Does.Contain("return null;"));
		}

		[Test]
		public void TheBaseGuardCountsALeaseClaimAsALeaseAndReadsNoOwnYardFarFromTheBase()
		{
			var fix = Fix();
			Assert.That(fix, Does.Contain("var holdsLease = mcvLeases.Holds(mcv.ActorID) || leaseClaimSites.ContainsKey(mcv.ActorID);"));
			Assert.That(fix, Does.Contain("if ((y - origin).Length <= radius)"), "a yard far from the base does not make the base redundant: the MCV may rebuild the base there");
		}
	}
}
