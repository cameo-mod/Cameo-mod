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
			Assert.That(seed, Does.Not.Contain(".Info"), "the seed reads no actor type itself");
			Assert.That(seed, Does.Contain("if (own)\n\t\t\t\t\tClassify(a, snapshot);"), "only OUR OWN actors are classified at the seed (no visibility question for them); the allies' wait for the first cursor pass");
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
		public void TheAddEventTestsOwnershipThenClassifiesTheOneActorAndTheRemoveEventForgetsItWithNoTypeReadInEither()
		{
			var fix = Fix();
			var add = fix.Substring(fix.IndexOf("void AssetAdded(Actor a)", StringComparison.Ordinal));
			add = add.Substring(0, add.IndexOf("// Ownership, life, visibility, and only then the type", StringComparison.Ordinal));
			Assert.That(add, Does.Contain("if (!assetIndexSeeded || !(a.Owner == player || allyPlayers.Contains(a.Owner)))\n\t\t\t\treturn;"), "ownership first");
			Assert.That(add, Does.Contain("assetIndex.Add(a.ActorID, a.Owner, a);\n\t\t\tClassify(a, snapshot);"), "the one new actor is classified (visibility before type, inside Classify): the snapshot is never behind a deploy or a production");
			Assert.That(add, Does.Contain("if (!assetIndexSeeded || !assetIndex.Remove(a.ActorID))\n\t\t\t\treturn;"), "an actor the index never held costs one dictionary miss");
			Assert.That(add, Does.Contain("snapshot.Forget(a);\n\t\t\tbuilding?.Forget(a);"), "a removed or re-owned actor leaves both the snapshot and the pass in progress");
			Assert.That(add, Does.Not.Contain(".Info"), "neither event reads an actor type itself");
		}

		[Test]
		public void ClassificationChecksOwnershipLifeAndVisibilityBeforeItReadsAnActorsType()
		{
			// R_EXPAND_FIX_04 finding 2 (the standing fog rule): an allied actor we cannot see is never classified. NB: the type is read AFTER visibility, not before it.
			var fix = Fix();
			var classify = fix.Substring(fix.IndexOf("void Classify(Actor a, AccessSnapshot into)", StringComparison.Ordinal));
			classify = classify.Substring(0, classify.IndexOf("// Called every bot tick: one page of the cursor pass.", StringComparison.Ordinal));
			var owner = classify.IndexOf("var own = a.Owner == player;", StringComparison.Ordinal);
			var life = classify.IndexOf("if (a.IsDead || !a.IsInWorld)", StringComparison.Ordinal);
			var visible = classify.IndexOf("a.CanBeViewedByPlayer(player)", StringComparison.Ordinal);
			var type = classify.IndexOf("a.Info.Name", StringComparison.Ordinal);
			var refinery = classify.IndexOf("CountsAsFieldRefinery(a.Info)", StringComparison.Ordinal);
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
		public void NoDecisionWalksTheIndexTheHandOutAndTheFallbackReadTheSnapshotLists()
		{
			// R_EXPAND_FIX_05 finding 1: after the seed there is no whole-index traversal anywhere; a decision reads the bounded snapshot lists, every entry re-checked.
			var fix = Fix();
			Assert.That(fix, Does.Not.Contain("BuildSnapshotNow"));
			Assert.That(fix, Does.Not.Contain("ownOnly"));
			Assert.That(System.Text.RegularExpressions.Regex.Matches(fix, "assetIndex\\.Page\\(").Count, Is.EqualTo(1), "the only traversal of the index is the cursor pass: one page of SnapshotPageEntries per bot tick");
			Assert.That(fix, Does.Contain("ReadAlliedAssets(snapshot, out var yards, out var refineries);"), "the per-tick context is built from the snapshot");
			var publish = fix.Substring(fix.IndexOf("bool TryPublishLeaseClaim(", StringComparison.Ordinal));
			publish = publish.Substring(0, publish.IndexOf("void ReleaseLeaseClaim(", StringComparison.Ordinal));
			Assert.That(publish, Does.Contain("if (!SiteFreshlyClear(site, mcv.ActorID, radius))"), "a grant decides on the fresh local check (Sol HOLD on a2ac688e), not the pass snapshot");
			var fresh = fix.Substring(fix.IndexOf("bool SiteFreshlyClear(", StringComparison.Ordinal));
			fresh = fresh.Substring(0, fresh.IndexOf("const int TeamSiteRetryTicks", StringComparison.Ordinal));
			Assert.That(fresh, Does.Contain("var local = LocalEvidence(site, radius);"));
			Assert.That(fresh, Does.Contain("ReadPhysicalMcvs(local)"));
			Assert.That(fresh, Does.Contain("ReadAlliedAssets(local, out var allyYards, out var allyRefineries);"));
			foreach (var body in new[] { publish, fresh })
			{
				Assert.That(body, Does.Not.Contain("ReadPhysicalMcvs(snapshot"), "neither the hand-out nor the fresh check reads the cursor-pass snapshot");
				Assert.That(body, Does.Not.Contain("ReadAlliedAssets(snapshot"), "neither the hand-out nor the fresh check reads the cursor-pass snapshot");
				Assert.That(body, Does.Not.Contain("ExpandContext()"), "not the per-tick context built earlier in the tick");
				Assert.That(body, Does.Not.Contain("assetIndex."), "neither walks the index (the seeded flag is a read, not a walk)");
			}
			var guard = fix.Substring(fix.IndexOf("bool McvFallbackAllowed(Actor mcv)", StringComparison.Ordinal));
			guard = guard.Substring(0, guard.IndexOf("#if CAMEO_DEV_LOGGING\n\t\treadonly HashSet<(int Field, string Reason)>", StringComparison.Ordinal));
			Assert.That(guard, Does.Not.Contain("assetIndex."), "nor does the F4 fallback");
		}

		[Test]
		public void EveryLeaseReleaseAlsoReleasesTheTeamClaim()
		{
			// One release path: the lease and its published claim go together (invalidation, abort, stall, holder gone).
			// M2-d 3b, Fable N2: the armed planner's McvIssuer partial holds the fifth site (the lease-lost sweep); the ladder partial holds none.
			var all = Planner() + Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.McvSafe.cs")
				+ Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.McvIssuer.cs") + Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.McvLadder.cs");
			Assert.That(all.Split("mcvLeases.Release(").Length - 1, Is.EqualTo(0), "no direct release outside the helper");
			Assert.That(all.Split("ReleaseMcvLease(").Length - 1, Is.EqualTo(5), "invalidation, abort, holder gone, stall, lease lost (McvIssuerSweep)");
			var fix = Fix();
			// M2-d 3a (Fable C1): the helper also ends the armed planner's unit lease in the same call; the book and the claim still go first.
			Assert.That(fix, Does.Contain("void ReleaseMcvLease(uint actorId)\n\t\t{\n\t\t\tmcvLeases.Release(actorId);\n\t\t\tReleaseLeaseClaim(actorId);\n\n"
				+ "\t\t\t// M2-d C1: the MCV's unit lease ends in the same call (a parting lease, C4), except inside that MCV's own armed ask, which holds it. Off = no entry.\n"
				+ "\t\t\tif (mcvIssuer.Count > 0 && mcvPlanCapture?.ActorID != actorId)\n\t\t\t\tEndMcvIssuerLease(actorId);\n\t\t}"));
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

			// R_EXPAND_FIX_05 finding 2, the IMMEDIATE post-load hand-out before the first replan: the site provider is asked for the leased MCV while no field has been scored. The saved site is held and returned,
			// the lease stays in the book and the claim stays in the registry, so B is still refused after the call.
			var beforeScores = Policy.LeaseSiteStepFor(false, false);
			Assert.That(beforeScores, Is.EqualTo(ExpansionPlannerBotModule.LeaseSiteStep.HoldSavedSite), "no scores yet: the restored lease is neither judged nor released");
			Assert.That(loaded.Holds(7), Is.True, "still leased after the provider ran");
			Assert.That(BWouldTakeTheSite(registry, nearTheSite), Is.False, "still claimed after the provider ran");

			// A's next hand-out of the MCV finds its own claim and keeps it (nothing to publish twice).
			var recordMatches = claimSites.TryGetValue(7, out var held) && held == LeaseSite;
			var present = registry.TryGetValue(("A", LeaseSite), out var existing);
			Assert.That(Policy.NextLeaseClaimStep(recordMatches, present && existing.Lease && existing.ActorId == 7, present), Is.EqualTo(ExpansionPlannerBotModule.LeaseClaimStep.Keep));

			// Once the first replan has scored the fields the lease is judged as it always was: it stands while its site is eligible, and goes when it is not.
			Assert.That(Policy.LeaseSiteStepFor(true, true), Is.EqualTo(ExpansionPlannerBotModule.LeaseSiteStep.Continue));
			Assert.That(Policy.LeaseSiteStepFor(true, false), Is.EqualTo(ExpansionPlannerBotModule.LeaseSiteStep.Release));
		}

		[Test]
		public void AnAlliedMcvThatBecameVisibleAfterThePassSkippedItStillRefusesTheHandOut()
		{
			// Sol HOLD on a2ac688e: an allied MCV that was not visible when the cursor pass reached its entry has no event when it becomes visible; the pass snapshot lacks it until the next pass.
			// The grant must not depend on the pass: it decides on the local evidence read at that moment, whatever the snapshot holds.
			var site = new CPos(60, 40);
			var radius = 20;
			var passSnapshotAlliedMcvs = new System.Collections.Generic.List<CPos>();
			var localEvidenceAlliedMcvs = new System.Collections.Generic.List<CPos> { new CPos(63, 42) };
			Assert.That(ExpansionPlannerBotModule.TakenByMcvSite(site, passSnapshotAlliedMcvs, radius), Is.False, "the stale snapshot would grant");
			Assert.That(ExpansionPlannerBotModule.TakenByMcvSite(site, localEvidenceAlliedMcvs, radius), Is.True, "the local evidence refuses");

			// Same for an allied yard or refinery that became visible since.
			Assert.That(Policy.AllyExcluded(site, new[] { new CPos(70, 40) }, new CPos[0], radius, 6), Is.True, "a visible allied yard within the radius excludes the site");

			var fix = Fix();
			var local = fix.Substring(fix.IndexOf("AccessSnapshot LocalEvidence(CPos site, int radiusCells)", StringComparison.Ordinal));
			local = local.Substring(0, local.IndexOf("// F3: own lease claims, by MCV", StringComparison.Ordinal));
			var circle = local.IndexOf("world.FindActorsInCircle(world.Map.CenterOfCell(site), WDist.FromCells(radiusCells + 1))", StringComparison.Ordinal);
			var owner = local.IndexOf("if (a.Owner == player || allyPlayers.Contains(a.Owner))", StringComparison.Ordinal);
			var classify = local.IndexOf("Classify(a, local);", StringComparison.Ordinal);
			Assert.That(circle, Is.GreaterThan(0), "a spatial query around the site, not the index");
			Assert.That(owner, Is.GreaterThan(circle), "ownership first: an enemy actor's type is never read");
			Assert.That(classify, Is.GreaterThan(owner), "life, visibility, then type happen inside Classify");
			Assert.That(local, Does.Not.Contain(".Info"));
			Assert.That(local, Does.Not.Contain("assetIndex."), "never a traversal of the index");

			// A refusal returns before any claim, lease or order is touched (nothing is released).
			var publish = fix.Substring(fix.IndexOf("bool TryPublishLeaseClaim(", StringComparison.Ordinal));
			publish = publish.Substring(0, publish.IndexOf("void ReleaseLeaseClaim(", StringComparison.Ordinal));
			var refuse = publish.IndexOf("return false;", StringComparison.Ordinal);
			var release = publish.IndexOf("ReleaseLeaseClaim(mcv.ActorID);", StringComparison.Ordinal);
			Assert.That(refuse, Is.GreaterThan(0));
			Assert.That(refuse, Is.LessThan(release), "the refusal precedes every release");
		}

		// Sol HOLD on be98ad48: the team-expansion path ranks and selects on the cursor-pass snapshot, then orders an MCV (RequestUnitProduction) or writes a claim (replacement, recovery acquire). This stands in for those three
		// decisions over the real site test (TakenByMcvSite): the candidate list is what the snapshot ranks, `freshAlliedMcvs` is what the player sees around the sites right now. What is NOT proven here: a run of the real planner
		// in a loaded game (no World exists in this test project; the order of the calls is pinned by source below) and a native run.
		sealed class TeamRun
		{
			public int Requests;
			public readonly System.Collections.Generic.Dictionary<CPos, string> Claims = new();
			public int ClaimWrites;
		}

		static CPos? AdmitOnFreshEvidence(TeamRun run, System.Collections.Generic.IEnumerable<CPos> rankedOnSnapshot, System.Collections.Generic.IReadOnlyList<CPos> freshAlliedMcvs, int radius)
		{
			// TrySelectExpansionRequest: the snapshot ranks, the fresh check admits; then TryAllocateExpansionRequestId, RequestUnitProduction, CommitExpansionRequest.
			foreach (var site in rankedOnSnapshot)
			{
				if (ExpansionPlannerBotModule.TakenByMcvSite(site, freshAlliedMcvs, radius))
					continue;

				run.Requests++;
				run.Claims[site] = "request";
				run.ClaimWrites++;
				return site;
			}

			return null;
		}

		static void ReplaceOnFreshEvidence(TeamRun run, System.Collections.Generic.IEnumerable<CPos> rankedOnSnapshot, System.Collections.Generic.IReadOnlyList<CPos> freshAlliedMcvs, int radius)
		{
			// RevalidatePendingExpansionSites, the replacement loop: the fresh check sits directly before the claim write; a refused site is skipped.
			foreach (var site in rankedOnSnapshot)
			{
				if (ExpansionPlannerBotModule.TakenByMcvSite(site, freshAlliedMcvs, radius))
					continue;

				run.Claims[site] = "replacement";
				run.ClaimWrites++;
				return;
			}
		}

		[Test]
		public void AnAlliedMcvVisibleAfterThePassSkippedItAdmitsNoTeamExpansionRequestAndWritesNoClaim()
		{
			var radius = 20;
			var site = new CPos(60, 40);
			var other = new CPos(120, 90);
			var staleSnapshotAlliedMcvs = new CPos[0];
			var freshAlliedMcvs = new[] { new CPos(63, 42) };

			// Control: with the stale snapshot as the evidence, the admission goes through next to the allied MCV (the defect).
			var stale = new TeamRun();
			Assert.That(AdmitOnFreshEvidence(stale, new[] { site }, staleSnapshotAlliedMcvs, radius), Is.EqualTo(site));
			Assert.That(stale.Requests, Is.EqualTo(1), "the defect: an MCV is ordered for a site beside an allied MCV the pass has not seen");

			// The one site is refused on fresh evidence: no production request, no claim written, the existing valid claim of ours is left as it was.
			var run = new TeamRun();
			run.Claims[site] = "ours, valid";
			Assert.That(AdmitOnFreshEvidence(run, new[] { site }, freshAlliedMcvs, radius), Is.Null);
			Assert.That(run.Requests, Is.EqualTo(0), "no production request");
			Assert.That(run.ClaimWrites, Is.EqualTo(0), "no claim write");
			Assert.That(run.Claims[site], Is.EqualTo("ours, valid"), "the existing valid claim is kept");

			// A refused site does not stop the next one: only a site that passes is requested, and exactly one request and one write result.
			var next = new TeamRun();
			Assert.That(AdmitOnFreshEvidence(next, new[] { site, other }, freshAlliedMcvs, radius), Is.EqualTo(other));
			Assert.That(next.Requests, Is.EqualTo(1));
			Assert.That(next.ClaimWrites, Is.EqualTo(1));
			Assert.That(next.Claims.ContainsKey(site), Is.False, "nothing was written for the refused site");

			// The replacement path (a pending request whose claim went invalid): the refused replacement is skipped and writes nothing; with none left the pending request keeps its place and no claim appears.
			var replace = new TeamRun();
			ReplaceOnFreshEvidence(replace, new[] { site }, freshAlliedMcvs, radius);
			Assert.That(replace.ClaimWrites, Is.EqualTo(0), "no replacement claim next to the allied MCV");
			Assert.That(replace.Claims, Is.Empty);
			ReplaceOnFreshEvidence(replace, new[] { site, other }, freshAlliedMcvs, radius);
			Assert.That(replace.Claims.Keys, Is.EquivalentTo(new[] { other }), "the first site that passes is written");
		}

		[Test]
		public void TheTeamExpansionAdmissionAndEveryClaimWriteRunTheFreshLocalCheckBeforeActing()
		{
			var team = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.TeamExpand.cs");
			var planner = Planner();
			var fix = Fix();

			// (1) the admission: TrySelectExpansionRequest asks TeamSiteFresh for each ranked candidate before it returns one, and the caller returns without a request when none is left.
			var select = team.Substring(team.IndexOf("bool TrySelectExpansionRequest(", StringComparison.Ordinal));
			select = select.Substring(0, select.IndexOf("bool HasLiveConstructionYard()", StringComparison.Ordinal));
			var freshAt = select.IndexOf("if (!TeamSiteFresh(candidate))\n\t\t\t\t\tcontinue;", StringComparison.Ordinal);
			Assert.That(freshAt, Is.GreaterThan(0), "a refused candidate is skipped");
			Assert.That(select.IndexOf("site = candidate;", StringComparison.Ordinal), Is.GreaterThan(freshAt), "the site is only taken after the fresh check");
			Assert.That(select.IndexOf("return true;", StringComparison.Ordinal), Is.GreaterThan(freshAt));
			Assert.That(select, Does.Not.Contain("Claims[(player, site)] ="), "selecting writes no claim (the read of the selected claim is not a write)");
			Assert.That(select, Does.Not.Contain("TryAdd("), "selecting adds no claim");
			var request = planner.Substring(planner.IndexOf("if (ExpansionClaimOn && (!TrySelectExpansionRequest(out selectedSite, out selectedClaim)", StringComparison.Ordinal));
			request = request.Substring(0, request.IndexOf("CommitExpansionRequest(mcvType, selectedSite, selectedClaim, requestId);", StringComparison.Ordinal));
			var selectCall = request.IndexOf("TrySelectExpansionRequest(", StringComparison.Ordinal);
			var allocate = request.IndexOf("TryAllocateExpansionRequestId(", StringComparison.Ordinal);
			var refuse = request.IndexOf("return;", StringComparison.Ordinal);
			var produce = request.IndexOf("unitBuilder.RequestUnitProduction(bot, mcvType);", StringComparison.Ordinal);
			Assert.That(selectCall, Is.GreaterThan(0), "the request path asks TrySelectExpansionRequest for the admitted site");
			Assert.That(allocate, Is.GreaterThan(selectCall));
			Assert.That(refuse, Is.GreaterThan(allocate), "no site left: return before anything is ordered");
			Assert.That(produce, Is.GreaterThan(refuse), "the production request comes after the refusal exit");

			// (2) the replacement claim write of RevalidatePendingExpansionSites, and the re-binding of a pending request through TrySelectExpansionRequest (1).
			var replace = team.Substring(team.IndexOf("foreach (var replacement in RankExpansionSites(registry, anchors))", StringComparison.Ordinal));
			replace = replace.Substring(0, replace.IndexOf("expansionPending[i] = pending with { X = replacement.X, Y = replacement.Y };", StringComparison.Ordinal));
			Assert.That(replace.IndexOf("!TeamSiteFresh(replacement)", StringComparison.Ordinal), Is.GreaterThan(replace.IndexOf("!LongMcvSiteAvailable(replacement)", StringComparison.Ordinal)));
			Assert.That(replace.IndexOf("!registry.Claims.TryAdd(", StringComparison.Ordinal), Is.GreaterThan(replace.IndexOf("!TeamSiteFresh(replacement)", StringComparison.Ordinal)), "the fresh check precedes the claim write");

			// (3) the recovery acquire (the same gap, same fix): the fresh check precedes both claim writes and a refusal returns false.
			var acquire = team.Substring(team.IndexOf("bool TryAcquire(CPos candidate)", StringComparison.Ordinal));
			acquire = acquire.Substring(0, acquire.IndexOf("expansionMcvSites[mcv.ActorID] = candidate;", StringComparison.Ordinal));
			var acquireFresh = acquire.IndexOf("if (McvAllyExclusionOn && !AcquireSiteClear(candidate, mcv.ActorID))\n\t\t\t\t\treturn false;", StringComparison.Ordinal);
			Assert.That(acquireFresh, Is.GreaterThan(0));
			Assert.That(acquire.IndexOf("registry.Claims[(player, candidate)] =", StringComparison.Ordinal), Is.GreaterThan(acquireFresh));
			Assert.That(acquire.IndexOf("registry.Claims.TryAdd(", StringComparison.Ordinal), Is.GreaterThan(acquireFresh));

			// The check itself: rule off = the old behaviour; a refusal is remembered for the retry window (no query per bot tick), writes no claim, and is dropped with the snapshot when the alliances change.
			var gate = fix.Substring(fix.IndexOf("bool TeamSiteAdmissible(CPos site)", StringComparison.Ordinal));
			gate = gate.Substring(0, gate.IndexOf("// The fresh gate for a team-expansion site:", StringComparison.Ordinal));
			Assert.That(gate, Does.Contain("if (!McvAllyExclusionOn)\n\t\t\t\treturn true;"));
			Assert.That(gate, Does.Contain("if (SiteFreshlyClear(site, null, McvReservationRadius()))\n\t\t\t\treturn true;"));
			Assert.That(gate, Does.Contain("teamSiteRefusedUntil[site] = now + TeamSiteRetryTicks;"));
			Assert.That(gate, Does.Contain("if (now < until)\n\t\t\t\t\treturn false;"));
			Assert.That(gate, Does.Not.Contain("Claims"), "the check writes no claim");
			Assert.That(fix, Does.Contain("const int TeamSiteRetryTicks = SnapshotRefreshTicks;"));
			var changed = fix.Substring(fix.IndexOf("void INotifyAlliancesChanged.AlliancesChanged()", StringComparison.Ordinal));
			changed = changed.Substring(0, changed.IndexOf("bool IsVisibleAlly(Actor a)", StringComparison.Ordinal));
			Assert.That(changed, Does.Contain("teamSiteRefusedUntil.Clear();"));
		}

		[Test]
		public void ARestoredLeaseIsHeldUntilTheFirstReplanHasScoredAndTheProviderReturnsTheSavedSiteWithoutReleasing()
		{
			var planner = Planner();
			Assert.That(planner, Does.Contain("bool scoresBuilt;"));
			Assert.That(planner, Does.Contain("LastScores = scores;\n\t\t\tscoresBuilt = true;"), "set by the replan that scored the fields");
			var site = planner.Substring(planner.IndexOf("if (mcvLeases.TryGet(mcv.ActorID, out var savedLease))", StringComparison.Ordinal));
			site = site.Substring(0, site.IndexOf("if (ExpansionClaimOn && RoleOf(mcv.Info) == McvRole.Expansion)", StringComparison.Ordinal));
			var step = site.IndexOf("ExpandFixPolicy.LeaseSiteStepFor(scoresBuilt, scoresBuilt && LastScores.Any(", StringComparison.Ordinal);
			// M2-d 3b, Fable N3: the hold sets the armed ask's Via empty explicitly, then returns the saved site (FieldSite(site, empty Via)).
			var hold = site.IndexOf("if (siteStep == LeaseSiteStep.HoldSavedSite)\n\t\t\t\t{", StringComparison.Ordinal);
			Assert.That(site, Does.Contain("\t\t\t\t\tif (mcvPlanCapture == mcv)\n\t\t\t\t\t\tmcvIssuer.SetVia(mcv.ActorID, ImmutableArray<CPos>.Empty);\n\n\t\t\t\t\treturn savedLease.Center;\n\t\t\t\t}"));
			var release = site.IndexOf("ReleaseMcvLease(mcv.ActorID);", StringComparison.Ordinal);
			Assert.That(step, Is.GreaterThan(0), "the eligibility scan only runs once scores exist");
			Assert.That(hold, Is.GreaterThan(step));
			Assert.That(release, Is.GreaterThan(hold), "the hold returns before any release");
			Assert.That(site, Does.Contain("if (siteStep == LeaseSiteStep.Release)"));
		}

		[Test]
		public void TheSiteStepIsHoldBeforeScoresAndTheOldVerdictAfter()
		{
			Assert.That(Policy.LeaseSiteStepFor(false, true), Is.EqualTo(ExpansionPlannerBotModule.LeaseSiteStep.HoldSavedSite), "eligibility is not even asked before scores exist");
			Assert.That(Policy.LeaseSiteStepFor(false, false), Is.EqualTo(ExpansionPlannerBotModule.LeaseSiteStep.HoldSavedSite));
			Assert.That(Policy.LeaseSiteStepFor(true, true), Is.EqualTo(ExpansionPlannerBotModule.LeaseSiteStep.Continue));
			Assert.That(Policy.LeaseSiteStepFor(true, false), Is.EqualTo(ExpansionPlannerBotModule.LeaseSiteStep.Release));
		}

		[Test]
		public void AnMcvsOwnLeaseClaimIsNotACompetitorOfThatMcvButEveryOtherClaimStillReserves()
		{
			// Found closing finding 2: without this, the lease-validity check released a lease whose claim sat on its own site (the claim is in the registry the reservation list reads).
			Assert.That(Policy.ClaimReservesAgainst(7, 7), Is.False, "the claim bound to the asking MCV");
			Assert.That(Policy.ClaimReservesAgainst(8, 7), Is.True, "a claim bound to another MCV");
			Assert.That(Policy.ClaimReservesAgainst(null, 7), Is.True, "an unbound claim (a request, an open claim)");
			Assert.That(Policy.ClaimReservesAgainst(7, null), Is.True, "nobody is asking: every claim reserves");
			Assert.That(Policy.ClaimReservesAgainst(null, null), Is.True);
			var planner = Planner();
			var centers = planner.Substring(planner.IndexOf("CPos[] McvReservationCenters(uint? exceptMcvId = null)", StringComparison.Ordinal));
			centers = centers.Substring(0, centers.IndexOf("bool LongMcvFieldEligible(FieldScore field, uint? exceptMcvId = null)", StringComparison.Ordinal));
			Assert.That(centers, Does.Contain("if (!ExpandFixPolicy.ClaimReservesAgainst(claim.ActorId, exceptMcvId))\n\t\t\t\t\t\tcontinue;"));
			Assert.That(centers, Does.Contain("centers.Add(key.Site);"));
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
			Assert.That(fix, Does.Contain("return !coveredByAlly && !TakenByMcvSite(site, taken, radius);"), "revalidated against the allied claims, the allied yards and refineries and the MCVs standing near");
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
			Assert.That(team, Does.Contain("&& (!McvAllyExclusionOn || ExpandFixPolicy.RetainOnFreshCheck(assetIndexSeeded, RetentionSiteClear(site, mcv.ActorID))))"), "a tracked site is returned only while the fresh check clears it (Sonnet HOLD point 1)");
			Assert.That(team, Does.Contain("&& claim.ActorId == mcv.ActorID && !ConflictingAllyClaim(registry, site) && TeamExpandSiteLegal(mcv, site)"),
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
			Assert.That(guard, Does.Contain("foreach (var y in snapshot.OwnYards)\n\t\t\t\t\tif (y.Owner == player && !y.IsDead && y.IsInWorld)\n\t\t\t\t\t\townYards++;"), "the present: the own-yard list the seed and the add and remove events keep current, each entry re-checked for life and owner");
			Assert.That(guard, Does.Contain("ownYards = ownYardCells.Count;"), "the replan's list only stands in while the index is unseeded");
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
		public void CrawlLinkStopEndsTheLinkAtOnceAndRecordsIt()
		{
			// EXPAND-FIX-01 F7 (TEXP-STOP-01): a field already in reach ends its link without the refinery wait; the stop is logged (crawl_stop), behind its own switch and ablation row.
			var planner = Planner();
			Assert.That(planner, Does.Contain("public readonly bool CrawlLinkStop = false;"), "off in code");
			Assert.That(planner, Does.Contain("var stopLink = CrawlLinkStopOn && reached >= 0;"));
			Assert.That(planner, Does.Contain("if (stopLink || crawlRefineryWait.Observe(reached, tick, Info.CrawlNoAdvanceParkTicks))"), "the wait is skipped only when the stop fires");
			Assert.That(planner, Does.Contain("RecordCrawlLinkStop(reached, tick);"));
			Assert.That(Fix(), Does.Contain("bool CrawlLinkStopOn => Info.CrawlLinkStop && !ablateCrawlLinkStop.Off(player, AblationIds.CrawlLinkStop);"));
			var log = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.DecisionLog.cs");
			Assert.That(log, Does.Contain("\"crawl_stop\""));
			Assert.That(log, Does.Contain("\"refinery_reachable\""));
		}

		[Test]
		public void DecisionLogRecordsTheF1ToF4Decisions()
		{
			// F1 anchor (once per snapshot), F2 field refusal (once per field and snapshot), F3 lease publish, F4 fallback guard: each on its decision path, observation only.
			var fix = Fix();
			var planner = Planner();
			Assert.That(fix, Does.Contain("RecordAllyAnchorsOnce(yards.Count);"), "F1 anchor record");
			Assert.That(planner, Does.Contain("&& RecordFieldAllyExcluded(center))"), "F2 field refusal record");
			Assert.That(fix, Does.Contain("RecordLeasePublished(mcv, site, world.WorldTick);"), "F3 publish record");
			Assert.That(fix, Does.Contain("RecordFallbackGuard(mcv, allowed, ownYards, world.WorldTick);"), "F4 fallback record");
			var log = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.DecisionLog.cs");
			foreach (var kind in new[] { "\"anchor_ally_yard\"", "\"field_rejected\"", "\"lease_published\"", "\"fallback_refused\"" })
				Assert.That(log, Does.Contain(kind), kind + " is a decision record");
		}

		[Test]
		public void AdmitForUsesOnlyTheBiddersOwnGate()
		{
			// Workhorse HOLD B1 (behaviour): a bid is admitted by its bidder's own gate; another seat's refusal does not depend on the caller; an unregistered bidder is refused.
			var admitters = new System.Collections.Generic.Dictionary<string, Func<CPos, bool>> { ["own"] = s => true, ["other"] = s => false };
			var site = new CPos(60, 40);
			Assert.That(Policy.AdmitFor(admitters, "own", site), Is.True);
			Assert.That(Policy.AdmitFor(admitters, "other", site), Is.False);
			Assert.That(Policy.AdmitFor(admitters, "unknown", site), Is.False, "fail closed for an unregistered bidder");
		}

		[Test]
		public void AnUnseededIndexKeepsADeferredSiteAndOnlyAProvenRefusalDemotes()
		{
			// Workhorse HOLD B2 (behaviour): after a load the index is unseeded, so the active site is kept; with the index seeded, a site the check refuses is demoted.
			Assert.That(Policy.RetainOnFreshCheck(false, false), Is.True, "unseeded = deferred: keep");
			Assert.That(Policy.RetainOnFreshCheck(true, false), Is.False, "seeded and blocked: demote");
			Assert.That(Policy.RetainOnFreshCheck(true, true), Is.True, "seeded and clear: keep");
		}

		[Test]
		public void SonnetHoldFixesAreWired()
		{
			// Sonnet HOLD on ab2bc460: (1) the bind and the retention fresh-check; (2) the registry Advance takes the fresh gate and a refused bid site takes no slot; (3) an unseeded index is not clear;
			// (4) the recovery acquire is cached per tick and capped; a proven refusal releases the own unbound claim.
			var team = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.TeamExpand.cs");
			var fix = Fix();
			Assert.That(team, Does.Contain("if (PendingReservationUsable(registry, pending) && TeamSiteAdmissible(site))"), "the bind is fresh-checked");
			Assert.That(team, Does.Contain("public void Advance(World world, int now)"));
			Assert.That(team, Does.Contain("if (ClaimedByAlly(bid.Player, site) || !ExpandFixPolicy.AdmitFor(Admitters, bid.Player, site))"), "a refused bid site takes no slot");
			Assert.That(team, Does.Not.Contain("registry.Advance(world, now, TeamSiteAdmissible)"), "the caller never judges another bidder bids");
			Assert.That(fix, Does.Contain("if (!assetIndexSeeded)\n\t\t\t\t\treturn false;"), "an unseeded index is not clear");
			Assert.That(fix, Does.Contain("const int AcquireQueryCapPerTick = 8;"));
			Assert.That(fix, Does.Contain("if (assetIndexSeeded)\n\t\t\t\tReleaseOwnUnboundClaim(site);"), "a proven refusal releases the own unbound claim");
		}

		[Test]
		public void EverySwitchIsOffInCodeAndArmedInTheGenericYaml()
		{
			var planner = Planner();
			foreach (var name in new[] { "McvAllyAccess", "McvAllyExclusion", "McvLeasePublish", "McvFallbackGuard", "CrawlLinkStop" })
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
