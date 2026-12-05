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

		// ---- the allied asset index and its snapshot (USER ruling 12-05: no per-tick world walk, no per-tick ally re-check; R_EXPAND_FIX_04: bounded traversal, seeded at load, visibility before type) ----

		static System.Collections.Generic.List<(uint Id, string Item)> PageOf(AssetIndex<string, string> index, uint cursor, int max)
		{
			var into = new System.Collections.Generic.List<(uint Id, string Item)>();
			index.Page(cursor, max, into);
			return into;
		}

		[Test]
		public void TheIndexListsEntriesInIdOrderWhateverTheInsertionOrder()
		{
			var index = new AssetIndex<string, string>();
			index.Add(30, "ally", "yard");
			index.Add(10, "ally", "refinery");
			index.Add(20, "me", "mcv");
			Assert.That(index.Count, Is.EqualTo(3));
			Assert.That(PageOf(index, 0, 10), Is.EqualTo(new[] { ((uint)10, "refinery"), ((uint)20, "mcv"), ((uint)30, "yard") }), "id order, whatever the insertion order");
		}

		[Test]
		public void AReAddReplacesTheEntryAndARemovalDropsIt()
		{
			var index = new AssetIndex<string, string>();
			index.Add(5, "ally", "depot");
			index.Add(5, "ally", "depot2");
			Assert.That(index.Count, Is.EqualTo(1), "one entry per actor");
			Assert.That(PageOf(index, 0, 10), Is.EqualTo(new[] { ((uint)5, "depot2") }));
			index.Add(1, "ally", "a");
			Assert.That(index.Remove(1), Is.True);
			Assert.That(index.Remove(1), Is.False);
			Assert.That(index.Remove(99), Is.False, "an unknown id is harmless");
			Assert.That(PageOf(index, 0, 10), Is.EqualTo(new[] { ((uint)5, "depot2") }));
			index.Clear();
			Assert.That(index.Count, Is.EqualTo(0));
			Assert.That(PageOf(index, 0, 10), Is.Empty);
		}

		[Test]
		public void APageIsBoundedAndTheCursorResumesWhereTheLastPageStopped()
		{
			// 100 entries, ids 0..99 (id 0 is a real actor id), 32 a page: every entry is visited exactly once, and no page is longer than its bound.
			var index = new AssetIndex<string, string>();
			for (uint id = 0; id < 100; id++)
				index.Add(id, "ally", "a" + id);

			var seen = new System.Collections.Generic.List<uint>();
			uint cursor = 0;
			var pages = 0;
			while (true)
			{
				var page = PageOf(index, cursor, 32);
				pages++;
				Assert.That(page.Count, Is.LessThanOrEqualTo(32), "a page never exceeds its bound");
				foreach (var (id, _) in page)
				{
					seen.Add(id);
					cursor = id + 1;
				}

				if (page.Count < 32)
					break;
			}

			Assert.That(pages, Is.EqualTo(4));
			Assert.That(seen, Has.Count.EqualTo(100));
			Assert.That(seen, Is.Ordered);
			Assert.That(seen[0], Is.EqualTo(0u), "the cursor is inclusive: id 0 is not skipped");
			Assert.That(new System.Collections.Generic.HashSet<uint>(seen), Has.Count.EqualTo(100), "none twice");
		}

		[Test]
		public void AnEntryRemovedOrAddedWhileAPassIsRunningNeitherSkipsNorRepeatsTheRest()
		{
			var index = new AssetIndex<string, string>();
			for (uint id = 10; id < 110; id += 10)
				index.Add(id, "ally", "a" + id);

			var first = PageOf(index, 0, 4);
			Assert.That(first.ConvertAll(e => e.Id), Is.EqualTo(new uint[] { 10, 20, 30, 40 }));
			index.Remove(20);
			index.Remove(50);
			index.Add(25, "ally", "new behind the cursor");
			index.Add(75, "ally", "new ahead of the cursor");
			var rest = PageOf(index, first[^1].Id + 1, 100);
			Assert.That(rest.ConvertAll(e => e.Id), Is.EqualTo(new uint[] { 60, 70, 75, 80, 90, 100 }),
				"the removed entry is gone, the entry added ahead is seen, the one added behind waits for the next pass");
		}

		[Test]
		public void APageOfNothingOrOfANonPositiveBoundIsEmpty()
		{
			var index = new AssetIndex<string, string>();
			Assert.That(PageOf(index, 0, 32), Is.Empty);
			index.Add(1, "ally", "a");
			Assert.That(PageOf(index, 0, 0), Is.Empty);
			Assert.That(PageOf(index, 0, -3), Is.Empty);
			Assert.That(PageOf(index, 2, 32), Is.Empty, "past the last id");
		}

		[Test]
		public void WhenAnAllianceEndsThePruneDropsThatPlayersEntriesAndKeepsTheOthers()
		{
			// Backstab: the survivors of the last team stop being allies of each other; their entries leave the index in one pass, once.
			var index = new AssetIndex<string, string>();
			index.Add(1, "me", "my mcv");
			index.Add(2, "ally1", "yard1");
			index.Add(3, "ally2", "yard2");
			index.Add(4, "ally1", "refinery1");
			var allies = new System.Collections.Generic.HashSet<string> { "ally2" };
			var dropped = index.Prune(owner => owner == "me" || allies.Contains(owner));
			Assert.That(dropped, Is.EqualTo(2));
			Assert.That(PageOf(index, 0, 10), Is.EqualTo(new[] { ((uint)1, "my mcv"), ((uint)3, "yard2") }), "our own entries stay, in order");
			Assert.That(index.Prune(owner => true), Is.EqualTo(0), "nothing to drop");
			Assert.That(index.Count, Is.EqualTo(2));
		}

		[Test]
		public void TheIndexIsSeededAtWorldLoadAndPagedByACursorNeverWalkedInFull()
		{
			var fix = Fix();
			Assert.That(fix, Does.Not.Contain("EnsureAssetIndex"), "no first-bot-tick seeding");
			Assert.That(fix, Does.Not.Contain("ActorsHavingTrait<"), "no trait-wide walks");
			Assert.That(fix, Does.Not.Contain("ScanAlliedAssets"));
			Assert.That(fix, Does.Not.Contain("assetIndexSeeded = false"), "no reseed: a player who becomes an ally later is unsupported, and said so");
			Assert.That(fix, Does.Not.Contain("assetIndex.Of("), "no whole-index iteration by kind");

			// The one world walk is the seed, and the seed runs from IWorldLoaded (the loading screen), before any bot tick.
			Assert.That(System.Text.RegularExpressions.Regex.Matches(fix, "in world\\.Actors\\)").Count, Is.EqualTo(1), "exactly one world walk");
			var loaded = fix.Substring(fix.IndexOf("void IWorldLoaded.WorldLoaded(World w, WorldRenderer wr)", StringComparison.Ordinal));
			loaded = loaded.Substring(0, loaded.IndexOf("HashSet<OpenRA.Player> ComputeAllyPlayers()", StringComparison.Ordinal));
			Assert.That(loaded, Does.Contain("SeedAssetIndex();"));
			var seed = fix.Substring(fix.IndexOf("void SeedAssetIndex()", StringComparison.Ordinal));
			seed = seed.Substring(0, seed.IndexOf("void AssetAdded(Actor a)", StringComparison.Ordinal));
			Assert.That(seed, Does.Contain("foreach (var a in world.Actors)"));
			Assert.That(seed, Does.Not.Contain(".Info"), "the seed tests ownership only; it reads no actor type");
			Assert.That(Planner(), Does.Contain("INotifyAlliancesChanged, IWorldLoaded"));
			Assert.That(Planner(), Does.Not.Contain("SeedAssetIndex"), "the bot tick seeds nothing");

			// A bot tick reads one bounded page; the snapshot the rules read is swapped in whole when the pass ends.
			Assert.That(fix, Does.Contain("const int SnapshotPageEntries = 32;"));
			Assert.That(fix, Does.Contain("var n = assetIndex.Page(buildFrom, SnapshotPageEntries, snapshotPage);"));
			Assert.That(fix, Does.Contain("buildFrom = id + 1;"));
			Assert.That(Planner(), Does.Contain("StepSnapshot();"));

			// Built once, kept from the world's add and remove events, updated by the one alliance-change notification.
			Assert.That(fix, Does.Contain("world.ActorAdded += AssetAdded;"));
			Assert.That(fix, Does.Contain("world.ActorRemoved += AssetRemoved;"));
			Assert.That(fix, Does.Contain("world.ActorAdded -= AssetAdded;"), "unhooked when the trait is disposed");
			Assert.That(fix, Does.Contain("void INotifyAlliancesChanged.AlliancesChanged()"));
			Assert.That(fix, Does.Contain("assetIndex.Prune(owner => owner == player || allyPlayers.Contains(owner));"));
			Assert.That(Planner(), Does.Contain("HookAssetIndex(info);"));

			// Only a planner with an armed row that reads the index hooks it.
			var hook = fix.Substring(fix.IndexOf("void HookAssetIndex(", StringComparison.Ordinal));
			Assert.That(hook, Does.Contain("info.McvAllyAccess || info.McvAllyExclusion || info.McvLeasePublish || info.McvFallbackGuard || info.CrawlAllyAnchor"));

			// The older crawl_ally_anchor reader (the cap and the target choice) reads the snapshot too: no world walk left in the planner for allied yards.
			var anchors = Planner().Substring(Planner().IndexOf("IReadOnlyList<CPos> CrawlAnchorCells()", StringComparison.Ordinal));
			anchors = anchors.Substring(0, anchors.IndexOf("/// <summary>", StringComparison.Ordinal));
			Assert.That(anchors, Does.Contain("ReadAlliedAssets(snapshot, out var allied, out _);"));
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
		public void AnAddedOrSeededActorIsOnlyTestedForOwnershipItsTypeIsNeverReadThere()
		{
			var fix = Fix();
			var add = fix.Substring(fix.IndexOf("void AssetAdded(Actor a)", StringComparison.Ordinal));
			add = add.Substring(0, add.IndexOf("// Ownership, life, visibility, and only then the type", StringComparison.Ordinal));
			Assert.That(add, Does.Contain("a.Owner == player || allyPlayers.Contains(a.Owner)"));
			Assert.That(add, Does.Not.Contain(".Info"), "the add and remove events read no actor type");
		}

		[Test]
		public void ClassificationChecksOwnershipLifeAndVisibilityBeforeItReadsAnActorsType()
		{
			// R_EXPAND_FIX_04 finding 2 (the standing fog rule): an allied actor we cannot see is never classified. NB: the type is read AFTER visibility, not before it.
			var fix = Fix();
			var classify = fix.Substring(fix.IndexOf("void Classify(Actor a, AccessSnapshot into, bool ownOnly = false)", StringComparison.Ordinal));
			classify = classify.Substring(0, classify.IndexOf("// Called every bot tick: one page of the cursor pass.", StringComparison.Ordinal));
			var owner = classify.IndexOf("var own = a.Owner == player;", StringComparison.Ordinal);
			var life = classify.IndexOf("if (a.IsDead || !a.IsInWorld)", StringComparison.Ordinal);
			var visible = classify.IndexOf("a.CanBeViewedByPlayer(player)", StringComparison.Ordinal);
			var type = classify.IndexOf("a.Info.Name", StringComparison.Ordinal);
			var refinery = classify.IndexOf("HasTraitInfo<RefineryInfo>", StringComparison.Ordinal);
			Assert.That(owner, Is.GreaterThan(0));
			Assert.That(life, Is.GreaterThan(owner));
			Assert.That(visible, Is.GreaterThan(life));
			Assert.That(type, Is.GreaterThan(visible), "the type is read only after the visibility check");
			Assert.That(refinery, Is.GreaterThan(visible));
			Assert.That(classify.IndexOf(".Info", StringComparison.Ordinal), Is.EqualTo(type + 1), "the first read of the actor's info is the type read, after visibility");
		}

		[Test]
		public void ARefusedReadOfTheSnapshotRechecksEveryEntryAndTheMcvTypeIsNotReadAgain()
		{
			var fix = Fix();
			var yards = fix.Substring(fix.IndexOf("void ReadAlliedAssets(", StringComparison.Ordinal));
			yards = yards.Substring(0, yards.IndexOf("List<(uint Id, CPos Cell)> ReadPhysicalMcvs(", StringComparison.Ordinal));
			Assert.That(yards, Does.Contain("if (IsVisibleAlly(a))"), "life, ownership and visibility are re-checked on every read");
			Assert.That(yards, Does.Not.Contain(".Info"), "the snapshot already holds the classification: no type read on the way out");
			var mcvs = fix.Substring(fix.IndexOf("List<(uint Id, CPos Cell)> ReadPhysicalMcvs(", StringComparison.Ordinal));
			mcvs = mcvs.Substring(0, mcvs.IndexOf("// F3 SAVE/LOAD", StringComparison.Ordinal));
			Assert.That(mcvs, Does.Contain("expansionMcvSites.ContainsKey(id) : !IsVisibleAlly(a))"));
			Assert.That(mcvs, Does.Not.Contain(".Info"));
		}

		[Test]
		public void AnAllianceChangeDropsEverythingDerivedFromTheOldAlliancesInTheSameCall()
		{
			// R_EXPAND_FIX_04 finding 2: no context built from the old alliances is served after the change, in the same tick or later.
			var fix = Fix();
			var changed = fix.Substring(fix.IndexOf("void INotifyAlliancesChanged.AlliancesChanged()", StringComparison.Ordinal));
			changed = changed.Substring(0, changed.IndexOf("// An allied actor counts only while it is alive", StringComparison.Ordinal));
			Assert.That(changed, Does.Contain("allyPlayers = ComputeAllyPlayers();"));
			Assert.That(changed, Does.Contain("snapshot = own;"), "the snapshot keeps only our own entries");
			Assert.That(changed, Does.Contain("building = null;"), "a pass in progress is abandoned");
			Assert.That(changed, Does.Contain("snapshotSerial++;"));
			Assert.That(changed, Does.Contain("expandContext = null;"));
			Assert.That(changed, Does.Contain("expandContextSerial = -1;"));
			Assert.That(fix, Does.Contain("if (expandContextTick == now && expandContextSerial == snapshotSerial)\n\t\t\t\treturn expandContext;"), "the per-tick context is also keyed by the snapshot serial");
			Assert.That(fix, Does.Contain("expandContextSerial = snapshotSerial;"));
		}

		[Test]
		public void TheHandOutAndTheFallbackReadThePresentNotThePerTickContext()
		{
			var fix = Fix();
			Assert.That(fix, Does.Contain("ReadAlliedAssets(snapshot, out var yards, out var refineries);"), "the per-tick context is built from the snapshot");
			var publish = fix.Substring(fix.IndexOf("bool TryPublishLeaseClaim(", StringComparison.Ordinal));
			publish = publish.Substring(0, publish.IndexOf("void ReleaseLeaseClaim(", StringComparison.Ordinal));
			Assert.That(publish, Does.Contain("var fresh = BuildSnapshotNow();"));
			Assert.That(publish, Does.Contain("ReadPhysicalMcvs(fresh)"));
			Assert.That(publish, Does.Contain("ReadAlliedAssets(fresh, out var allyYards, out var allyRefineries);"));
			Assert.That(publish, Does.Not.Contain("ExpandContext()"));
			Assert.That(publish, Does.Not.Contain("ReadAlliedAssets(snapshot"), "never the pass snapshot");
			Assert.That(publish, Does.Not.Contain("ReadPhysicalMcvs(snapshot"), "never the pass snapshot");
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

		// The lease claim is derived state (the claim is not saved; the lease it follows is, and a load publishes the claim again: see the save/load tests below).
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

		// A travelling MCV, a save and a load in the middle, then a competing decision. What runs here is the real save format and restore (McvLeaseSave), the real lease book (McvLeaseBook), the real step rule
		// (NextLeaseClaimStep) and the real site test (TakenByMcvSite); only the World and the Player are stood in for by a dictionary (the registry) and strings, which this test project cannot construct.
		// What is NOT proven here: the engine's own order of ResolveTraitData against the first bot tick (pinned below by source) and a run in a real loaded game (not done: no game runs for this package).
		static readonly CPos LeaseSite = new(60, 40);

		static bool BWouldTakeTheSite(System.Collections.Generic.Dictionary<(string Owner, CPos Site), (uint ActorId, bool Lease)> registry, CPos field)
		{
			// What planner B's decision reads: A's claims bound to a live MCV of A, then the site test.
			var centers = new System.Collections.Generic.List<CPos>();
			foreach (var (key, claim) in registry)
				if (key.Owner == "A" && Policy.AlliedClaimCounts(true, true, 0, 0) && claim.ActorId != 0)
					centers.Add(key.Site);

			return !ExpansionPlannerBotModule.TakenByMcvSite(field, centers, 20);
		}

		[Test]
		public void ATravellingMcvsLeaseSurvivesASaveAndItsClaimStandsBeforeAnAllyDecidesOnTheSite()
		{
			var registry = new System.Collections.Generic.Dictionary<(string Owner, CPos Site), (uint ActorId, bool Lease)>();
			var claimSites = new System.Collections.Generic.Dictionary<uint, CPos>();
			var book = new McvLeaseBook();
			var nearTheSite = new CPos(62, 41);

			// Planner A hands MCV 7 out: the lease, and its claim published in the same step.
			book.Grant(7, 12, LeaseSite, new CPos(10, 10), 100);
			registry[("A", LeaseSite)] = (7, true);
			claimSites[7] = LeaseSite;
			Assert.That(BWouldTakeTheSite(registry, nearTheSite), Is.False, "while A holds the site, B is refused it");

			// THE SAVE: what IssueTraitData writes. The claim is derived and is not in it; the lease is.
			var text = ExpansionPlannerBotModule.McvLeaseSave.Encode(ExpansionPlannerBotModule.McvLeaseSave.Collect(book, claimSites, id => id == 7));

			// THE LOAD: a fresh world, a fresh planner, an empty registry and an empty book.
			registry.Clear();
			claimSites.Clear();
			var loaded = new McvLeaseBook();
			Assert.That(BWouldTakeTheSite(registry, nearTheSite), Is.True, "the window the restore closes: with no claim at all, B would take the site");

			// ResolveTraitData, before any bot ticks: the lease goes back into the book and its claim is published in the same call.
			var restored = ExpansionPlannerBotModule.McvLeaseSave.Restore(ExpansionPlannerBotModule.McvLeaseSave.Decode(text), loaded, true, 0,
				site => registry.ContainsKey(("A", site)), (id, site) =>
				{
					registry[("A", site)] = (id, true);
					claimSites[id] = site;
				});

			Assert.That(restored, Is.EqualTo(1));
			Assert.That(BWouldTakeTheSite(registry, nearTheSite), Is.False, "the claim stands at the load: B's first decision of the loaded game is refused");
			Assert.That(loaded.Holds(7), Is.True);
			Assert.That(loaded.TryGet(7, out var lease), Is.True);
			Assert.That(lease.Center, Is.EqualTo(LeaseSite));
			Assert.That(loaded.FieldOf(7), Is.EqualTo(-1), "the field index is not kept: fields are rebuilt after a load");

			// A's next hand-out of the MCV finds its own claim and keeps it (nothing to publish twice).
			var recordMatches = claimSites.TryGetValue(7, out var held) && held == LeaseSite;
			var present = registry.TryGetValue(("A", LeaseSite), out var existing);
			Assert.That(Policy.NextLeaseClaimStep(recordMatches, present && existing.Lease && existing.ActorId == 7, present), Is.EqualTo(ExpansionPlannerBotModule.LeaseClaimStep.Keep));
		}

		[Test]
		public void AClaimTheRegistryLosesLaterIsStillRebuiltByTheHandOut()
		{
			// The record says published, the registry lost the claim (its own cleanup): the next hand-out publishes again.
			Assert.That(Policy.NextLeaseClaimStep(true, false, false), Is.EqualTo(ExpansionPlannerBotModule.LeaseClaimStep.Publish));
		}

		[Test]
		public void OnlyTheLeasesOfLiveOwnedMcvsAreSavedAndOnceEach()
		{
			var book = new McvLeaseBook();
			book.Grant(7, 1, new CPos(60, 40), new CPos(1, 1), 0);
			book.Grant(8, 2, new CPos(70, 70), new CPos(1, 1), 0);
			var claimOnly = new System.Collections.Generic.Dictionary<uint, CPos> { [7] = new CPos(60, 40), [9] = new CPos(90, 10), [10] = new CPos(5, 5) };
			var saved = ExpansionPlannerBotModule.McvLeaseSave.Collect(book, claimOnly, id => id != 8 && id != 10);
			Assert.That(saved.ConvertAll(l => l.ActorId), Is.EqualTo(new uint[] { 7, 9 }), "8 and 10 are not live and ours; 7 is listed once; 9 has a claim and no book entry; id order");
			Assert.That(ExpansionPlannerBotModule.McvLeaseSave.Collect(new McvLeaseBook(), new System.Collections.Generic.Dictionary<uint, CPos>(), id => true), Is.Empty);
		}

		[Test]
		public void ALoadNeverReplacesAClaimAlreadyOnTheSiteAndNoPublisherStillFillsTheBook()
		{
			var saved = new[] { new ExpansionPlannerBotModule.SavedLease(7, 60, 40), new ExpansionPlannerBotModule.SavedLease(8, 80, 80) };
			var book = new McvLeaseBook();
			var published = new System.Collections.Generic.List<uint>();
			ExpansionPlannerBotModule.McvLeaseSave.Restore(saved, book, true, 5, site => site == new CPos(60, 40), (id, site) => published.Add(id));
			Assert.That(published, Is.EqualTo(new uint[] { 8 }), "a claim already on the site (restored from the team-expansion state) is not replaced");
			Assert.That(book.Holds(7), Is.True);
			Assert.That(book.Holds(8), Is.True);

			var bookOnly = new McvLeaseBook();
			ExpansionPlannerBotModule.McvLeaseSave.Restore(saved, bookOnly, true, 5, site => false, null);
			Assert.That(bookOnly.Count, Is.EqualTo(2), "McvLeasePublish off: the book is restored, nothing is published");

			var claimsOnly = new McvLeaseBook();
			var again = new System.Collections.Generic.List<uint>();
			ExpansionPlannerBotModule.McvLeaseSave.Restore(saved, claimsOnly, false, 5, site => false, (id, site) => again.Add(id));
			Assert.That(claimsOnly.Count, Is.EqualTo(0), "FieldCoverage off: no lease book");
			Assert.That(again, Is.EqualTo(new uint[] { 7, 8 }));
		}

		[Test]
		public void ADamagedForeignOrDuplicatedLeaseTextRestoresNothing()
		{
			Assert.That(ExpansionPlannerBotModule.McvLeaseSave.Decode(null), Is.Empty);
			Assert.That(ExpansionPlannerBotModule.McvLeaseSave.Decode(""), Is.Empty);
			Assert.That(ExpansionPlannerBotModule.McvLeaseSave.Decode("this is not base64!"), Is.Empty);
			Assert.That(ExpansionPlannerBotModule.McvLeaseSave.Decode(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("{\"not\":\"an array\"}"))), Is.Empty);
			Assert.That(ExpansionPlannerBotModule.McvLeaseSave.Decode(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("[null]"))), Is.Empty);
			var twice = ExpansionPlannerBotModule.McvLeaseSave.Encode(new[]
			{
				new ExpansionPlannerBotModule.SavedLease(7, 1, 1),
				new ExpansionPlannerBotModule.SavedLease(7, 2, 2),
			});
			Assert.That(ExpansionPlannerBotModule.McvLeaseSave.Decode(twice), Is.Empty, "one lease per MCV");

			var good = ExpansionPlannerBotModule.McvLeaseSave.Encode(new[] { new ExpansionPlannerBotModule.SavedLease(7, 60, 40) });
			var back = ExpansionPlannerBotModule.McvLeaseSave.Decode(good);
			Assert.That(back, Has.Length.EqualTo(1));
			Assert.That((back[0].ActorId, back[0].X, back[0].Y), Is.EqualTo(((uint)7, 60, 40)));
		}

		[Test]
		public void TheLeaseTravelsWithTheSaveWhateverTheTeamExpansionSwitchAndTheLoadRestoresItAfterTheTeamClaims()
		{
			var team = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.TeamExpand.cs");

			// Written before the team-expansion early return, so a game with the atlas off still saves it.
			var issue = team.Substring(team.IndexOf("List<MiniYamlNode> IGameSaveTraitData.IssueTraitData(Actor self)", StringComparison.Ordinal));
			issue = issue.Substring(0, issue.IndexOf("static SavedCell[] SaveCells(", StringComparison.Ordinal));
			var write = issue.IndexOf("new MiniYamlNode(McvLeaseSave.Key, McvLeaseSave.Encode(leaseSave))", StringComparison.Ordinal);
			var early = issue.IndexOf("if (!ExpansionAtlasOn)", StringComparison.Ordinal);
			Assert.That(write, Is.GreaterThan(0));
			Assert.That(write, Is.LessThan(early), "the lease is saved even with the team expansion off");

			// Read at the load: the team claims first, then the leases, before the method returns (so before any bot tick); never in a replay.
			var resolve = team.Substring(team.IndexOf("void IGameSaveTraitData.ResolveTraitData(Actor self, MiniYaml data)", StringComparison.Ordinal));
			resolve = resolve.Substring(0, resolve.IndexOf("void ResolveExpansionState(MiniYaml data)", StringComparison.Ordinal));
			var replay = resolve.IndexOf("if (world.IsReplay)", StringComparison.Ordinal);
			var expansion = resolve.IndexOf("ResolveExpansionState(data);", StringComparison.Ordinal);
			var leases = resolve.IndexOf("RestoreMcvLeases(McvLeaseSave.Decode(leaseNode.Value.Value));", StringComparison.Ordinal);
			Assert.That(replay, Is.GreaterThanOrEqualTo(0));
			Assert.That(expansion, Is.GreaterThan(replay));
			Assert.That(leases, Is.GreaterThan(expansion), "a restored lease never replaces a claim restored by the team-expansion state");

			// The claim itself stays derived: not in the team-expansion save, which keeps its version.
			Assert.That(team, Does.Contain("var claims = registry.Claims.Where(kv => kv.Key.Owner == player && !kv.Value.Lease)"));
			Assert.That(team, Does.Contain("const int ExpansionSaveVersion = 4;"));

			var fix = Fix();
			Assert.That(fix, Does.Contain("public const string Key = \"McvLeasesV1\";"));
			Assert.That(fix, Does.Contain("registry.Claims[(player, site)] = new ExpansionClaim(player, now, id, 0, Lease: true);"));
			Assert.That(fix, Does.Contain("if (saved.Length == 0 || !(Info.FieldCoverage || McvLeasePublishOn))"));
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
			Assert.That(planner, Does.Contain("// EXPAND-FIX-01 F3: the own MCV lease sites go to the team board every replan"));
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

		// ---- F4: the base fallback (USER ruling 12-05: base deploy ONLY when the bot has no construction yard at all) ----

		[Test]
		public void TheBaseFallbackIsForAPlayerWithNoConstructionYardAtAll()
		{
			Assert.That(Policy.FallbackAllowed(false), Is.True, "no yard anywhere: the MCV is the last-yard recovery");
			Assert.That(Policy.FallbackAllowed(true), Is.False, "any yard, at the base or remote: no base deploy, the MCV waits or takes the next field");
		}

		[Test]
		public void TheGuardCountsTheOwnYardsNowAndNeverByDistanceToTheBase()
		{
			var fix = Fix();
			var guard = fix.Substring(fix.IndexOf("bool McvFallbackAllowed(Actor mcv)", StringComparison.Ordinal));
			guard = guard.Substring(0, guard.IndexOf("#if CAMEO_DEV_LOGGING\n\t\treadonly HashSet<(int Field, string Reason)>", StringComparison.Ordinal));
			Assert.That(guard, Does.Contain("var ownYards = assetIndexSeeded ? BuildSnapshotNow(true).OwnYards.Count : ownYardCells.Count;"), "the present, from a fresh own-only pass over the index");
			Assert.That(guard, Does.Contain("ExpandFixPolicy.FallbackAllowed(ownYards > 0)"));
			Assert.That(guard, Does.Not.Contain("origin"), "a remote yard counts: no distance to the base is read");
			Assert.That(guard, Does.Not.Contain("holdsLease"));
			Assert.That(guard, Does.Not.Contain("Length <="));
			Assert.That(Planner(), Does.Not.Contain("McvFallbackBaseRadiusCells"), "the radius knob is gone with the rule that used it");
		}

		[Test]
		public void AReplanThatFindsNoBuildingStillRefreshesTheOwnYardCacheBeforeItReturns()
		{
			// R_EXPAND_FIX_04 finding 4: the cache is assigned from the same walk, before the early return, exactly once.
			var planner = Planner();
			Assert.That(System.Text.RegularExpressions.Regex.Matches(planner, "ownYardCells = yardCells;").Count, Is.EqualTo(1));
			var assign = planner.IndexOf("ownYardCells = yardCells;", StringComparison.Ordinal);
			var early = planner.IndexOf("Idle(\"no own building gives buildable area\");", StringComparison.Ordinal);
			Assert.That(assign, Is.GreaterThan(0));
			Assert.That(assign, Is.LessThan(early), "a destroyed last yard is not kept in the cache by the early return");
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
			Assert.That(planner, Does.Not.Contain("McvFallbackBaseRadiusCells"), "the F4 radius knob is gone (USER ruling 12-05)");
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
	}
}
