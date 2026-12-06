#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// TEAM-EXPAND P1 activation blockers: the save text round-trips every estimator/claim field, a damaged text restores nothing,
	// and a produced MCV binds to an expansion request only in FIFO order and only when it answers one.
	[TestFixture]
	public sealed class TeamExpandSaveBindTest
	{
		static string Source() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.TeamExpand.cs")).Replace("\r\n", "\n");

		static ExpansionPlannerBotModule.SavedExpansion Sample() => new(
			2, 41,
			[new(3, 4, 900, null), new(9, 9, 0, 77u)],
			[new(77u, new(9, 9))],
			[new(1, 2), new(5, 6)], 1200, 2,
			[new(3, 4, 800, "mcv", null), new(7, 7, 850, "mcv", 12u)],
			750, 4000, 123456789012L,
			[new(10, 10), new(10, 11)], 1, []);

		[Test]
		public void TheSaveTextRoundTripsEveryField()
		{
			var state = Sample();
			var text = ExpansionPlannerBotModule.ExpansionSave.Encode(state);
			var back = ExpansionPlannerBotModule.ExpansionSave.Decode(text);
			Assert.That(back, Is.Not.Null);
			Assert.That(back.Version, Is.EqualTo(2));
			Assert.That(back.Epoch, Is.EqualTo(41));
			Assert.That(back.Claims, Is.EqualTo(state.Claims));
			Assert.That(back.Mcvs, Is.EqualTo(state.Mcvs));
			Assert.That(back.BidSites, Is.EqualTo(state.BidSites));
			Assert.That(back.BidDeadline, Is.EqualTo(1200));
			Assert.That(back.BidLimit, Is.EqualTo(2));
			Assert.That(back.Pending, Is.EqualTo(state.Pending));
			Assert.That(back.ForecastTick, Is.EqualTo(750));
			Assert.That(back.Deadline, Is.EqualTo(4000));
			Assert.That(back.Stock, Is.EqualTo(123456789012L));
			Assert.That(back.Observed, Is.EqualTo(state.Observed));
			Assert.That(ExpansionPlannerBotModule.ExpansionSave.Encode(back), Is.EqualTo(text), "encode is deterministic");
		}

		[Test]
		public void ADamagedForeignOrOtherVersionTextRestoresNothing()
		{
			Assert.That(ExpansionPlannerBotModule.ExpansionSave.Decode(null), Is.Null);
			Assert.That(ExpansionPlannerBotModule.ExpansionSave.Decode(string.Empty), Is.Null);
			Assert.That(ExpansionPlannerBotModule.ExpansionSave.Decode("not base64 !!"), Is.Null);
			Assert.That(ExpansionPlannerBotModule.ExpansionSave.Decode(Convert.ToBase64String(new byte[] { 1, 2, 3 })), Is.Null);
			Assert.That(ExpansionPlannerBotModule.ExpansionSave.Decode(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("{\"Version\":1}"))), Is.Null);
			var wrong = ExpansionPlannerBotModule.ExpansionSave.Encode(Sample() with { Version = 4 });
			Assert.That(ExpansionPlannerBotModule.ExpansionSave.Decode(wrong), Is.Null);
		}

		[Test]
		public void MissingArraysDecodeAsEmpty()
		{
			var json = "{\"Version\":2,\"Epoch\":5,\"BidLimit\":0,\"Deadline\":2147483647}";
			var back = ExpansionPlannerBotModule.ExpansionSave.Decode(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json)));
			Assert.That(back, Is.Not.Null);
			Assert.That(back.Claims, Is.Empty);
			Assert.That(back.Pending, Is.Empty);
			Assert.That(back.Observed, Is.Empty);
		}

		static ExpansionPlannerBotModule.PendingExpansion[] Queue() =>
		[
			new(1, 1, 100, "mcv", null),
			new(2, 2, 200, "mcv", 12u),
			new(3, 3, 300, "other", null),
		];

		[Test]
		public void AProducedMcvBindsToTheOldestRequestOfItsType()
		{
			Assert.That(ExpansionPlannerBotModule.ExpansionRequestBinder.Match(Queue(), "mcv", 99u, true), Is.EqualTo(0));
			Assert.That(ExpansionPlannerBotModule.ExpansionRequestBinder.Match(Queue(), "other", 99u, true), Is.EqualTo(2));
		}

		[Test]
		public void ARequestThatRecordedItsFactoryBindsOnThatFactoryFirst()
		{
			Assert.That(ExpansionPlannerBotModule.ExpansionRequestBinder.Match(Queue(), "mcv", 12u, true), Is.EqualTo(1));
		}

		[Test]
		public void KnownOtherFactoryDoesNotMatchTheFifoFallback()
		{
			ExpansionPlannerBotModule.PendingExpansion[] pending = [new(1, 1, 100, "mcv", 12u)];
			Assert.That(ExpansionPlannerBotModule.ExpansionRequestBinder.Match(pending, "mcv", 99u, true), Is.EqualTo(-1));
		}

		[Test]
		public void V4RoundTripsOwnedPendingClaimsAndSeparateRecoveryHints()
		{
			var state = Sample() with
			{
				Version = 4, NextRequestId = 3,
				Claims = [new(3, 4, 900, null, 1), new(9, 9, 0, 77u)],
				Pending = [new(3, 4, 800, "mcv", null, 1), new(7, 7, 850, "mcv", null, 2)],
				RecoveryHints = [new(88u, new(15, 16))],
			};
			var text = ExpansionPlannerBotModule.ExpansionSave.Encode(state);
			var decoded = ExpansionPlannerBotModule.ExpansionSave.Decode(text);
			Assert.That(ExpansionPlannerBotModule.ExpansionSave.Encode(decoded), Is.EqualTo(text));
			Assert.That(decoded.RecoveryHints, Is.EqualTo(state.RecoveryHints));
			var orphan = state with { Claims = [new(3, 4, 900, null, 2)] };
			Assert.That(ExpansionPlannerBotModule.ExpansionSave.Decode(ExpansionPlannerBotModule.ExpansionSave.Encode(orphan)), Is.Null);
		}

		[Test]
		public void V3MigratesWithNoRecoveryHintsAndV2ActorMappingStillLoads()
		{
			var v3 = new ExpansionPlannerBotModule.SavedExpansion(
				3, 1, [new(4, 5, 500, 77u)], [new(77u, new(4, 5))], [], int.MaxValue, 0,
				[], 0, int.MaxValue, 0, [], 2);
			var migrated = ExpansionPlannerBotModule.ExpansionSave.Decode(ExpansionPlannerBotModule.ExpansionSave.Encode(v3));
			Assert.That(migrated, Is.Not.Null);
			Assert.That(migrated.RecoveryHints, Is.Empty);

			var v2 = v3 with { Version = 2, NextRequestId = 1 };
			Assert.That(ExpansionPlannerBotModule.ExpansionSave.Decode(ExpansionPlannerBotModule.ExpansionSave.Encode(v2)), Is.Not.Null);

			var legacyOrphan = v3 with { Mcvs = [new(77u, new(4, 5)), new(88u, new(8, 9))] };
			var legacyDecoded = ExpansionPlannerBotModule.ExpansionSave.Decode(ExpansionPlannerBotModule.ExpansionSave.Encode(legacyOrphan));
			Assert.That(legacyDecoded, Is.Not.Null, "legacy unclaimed mappings remain migratable");
			Assert.That(ExpansionPlannerBotModule.ExpansionSave.HasExactActorClaim(legacyDecoded.Mcvs[1], legacyDecoded.Claims), Is.False);
			Assert.That(ExpansionPlannerBotModule.ExpansionSave.HasExactActorClaim(v3.Mcvs[0], v3.Claims), Is.True);
		}

		[TestCase(2)]
		[TestCase(3)]
		public void LegacyUnclaimedMcvMappingsSurviveRestoreV4SaveRestoreAndNoSiteRetries(int version)
		{
			var legacy = new ExpansionPlannerBotModule.SavedExpansion(
				version, 1, [new(4, 5, 500, 77u)], [new(77u, new(4, 5)), new(88u, new(8, 9))],
				[], int.MaxValue, 0, [], 0, int.MaxValue, 0, [], 1, []);
			var decodedLegacy = ExpansionPlannerBotModule.ExpansionSave.Decode(ExpansionPlannerBotModule.ExpansionSave.Encode(legacy));
			Assert.That(decodedLegacy, Is.Not.Null);

			var active = new Dictionary<uint, OpenRA.CPos>();
			var hints = new Dictionary<uint, OpenRA.CPos>();
			ExpansionPlannerBotModule.ExpansionSave.RestoreMcvSiteMappings(decodedLegacy, active, hints);
			Assert.That(active, Is.EquivalentTo(new[] { new KeyValuePair<uint, OpenRA.CPos>(77, new(4, 5)) }));
			Assert.That(hints, Is.EquivalentTo(new[] { new KeyValuePair<uint, OpenRA.CPos>(88, new(8, 9)) }));

			for (var retry = 0; retry < 3; retry++)
				if (!ExpansionPlannerBotModule.ExpansionMcvRecoveryPolicy.KeepHint(true, acquiredSite: false, explicitRelease: false))
					hints.Remove(88);
			Assert.That(hints.ContainsKey(88), Is.True, "no-site retries preserve the migrated actor hint");

			var v4 = new ExpansionPlannerBotModule.SavedExpansion(
				4, decodedLegacy.Epoch, decodedLegacy.Claims,
				active.Select(kv => new ExpansionPlannerBotModule.SavedMcv(kv.Key,
					new ExpansionPlannerBotModule.SavedCell(kv.Value.X, kv.Value.Y))).ToArray(),
				decodedLegacy.BidSites, decodedLegacy.BidDeadline, decodedLegacy.BidLimit, decodedLegacy.Pending,
				decodedLegacy.ForecastTick, decodedLegacy.Deadline, decodedLegacy.Stock, decodedLegacy.Observed, 1,
				hints.Select(kv => new ExpansionPlannerBotModule.SavedMcv(kv.Key,
					new ExpansionPlannerBotModule.SavedCell(kv.Value.X, kv.Value.Y))).ToArray());
			var decodedV4 = ExpansionPlannerBotModule.ExpansionSave.Decode(ExpansionPlannerBotModule.ExpansionSave.Encode(v4));
			Assert.That(decodedV4, Is.Not.Null);
			var restoredActive = new Dictionary<uint, OpenRA.CPos>();
			var restoredHints = new Dictionary<uint, OpenRA.CPos>();
			ExpansionPlannerBotModule.ExpansionSave.RestoreMcvSiteMappings(decodedV4, restoredActive, restoredHints);
			Assert.That(restoredActive, Is.EquivalentTo(active));
			Assert.That(restoredHints, Is.EquivalentTo(hints));
		}

		[Test]
	public void V3RejectsActorClaimsWithoutAnExactReverseMcvMapping()
	{
		var valid = new ExpansionPlannerBotModule.SavedExpansion(
			3, 1, [new(4, 5, 500, 77u)], [new(77u, new(4, 5))], [], int.MaxValue, 0,
			[], 0, int.MaxValue, 0, [], 1);
		Assert.That(ExpansionPlannerBotModule.ExpansionSave.Decode(ExpansionPlannerBotModule.ExpansionSave.Encode(valid)), Is.Not.Null);

		var missingReverse = valid with { Mcvs = [] };
		Assert.That(ExpansionPlannerBotModule.ExpansionSave.Decode(ExpansionPlannerBotModule.ExpansionSave.Encode(missingReverse)), Is.Null);

		var wrongSite = valid with { Mcvs = [new(77u, new(5, 5))] };
		Assert.That(ExpansionPlannerBotModule.ExpansionSave.Decode(ExpansionPlannerBotModule.ExpansionSave.Encode(wrongSite)), Is.Null);

		var duplicateActorClaims = valid with { Claims = [new(4, 5, 500, 77u), new(6, 7, 500, 77u)] };
		Assert.That(ExpansionPlannerBotModule.ExpansionSave.Decode(ExpansionPlannerBotModule.ExpansionSave.Encode(duplicateActorClaims)), Is.Null);
	}

	[Test]
	public void V3AllowsAnUnclaimedActorSpecificRecoveryHint()
	{
		var state = new ExpansionPlannerBotModule.SavedExpansion(
			3, 1, [], [new(77u, new(4, 5))], [], int.MaxValue, 0,
			[], 0, int.MaxValue, 0, [], 1);
		Assert.That(ExpansionPlannerBotModule.ExpansionSave.Decode(ExpansionPlannerBotModule.ExpansionSave.Encode(state)), Is.Not.Null);
	}

	[Test]
	public void AProducedActorKeepsItsMatchedRecoveryHintWhenTheLeaseIsInvalid()
	{
		var source = Source();
		var callback = source.IndexOf("void INotifyOtherProduction.UnitProducedByOther", StringComparison.Ordinal);
		var remove = source.IndexOf("expansionPending.RemoveAt(index);", callback, StringComparison.Ordinal);
		var reservationCheck = source.IndexOf("if (PendingReservationUsable(registry, pending) && TeamSiteAdmissible(site))", remove, StringComparison.Ordinal);
		var bindClaim = source.IndexOf("registry.Claims[(player, site)] = claim with { ActorId = produced.ActorID, RequestId = 0 };", reservationCheck, StringComparison.Ordinal);
		var recoveryHint = source.IndexOf("expansionMcvSites[produced.ActorID] = site;", bindClaim, StringComparison.Ordinal);
		Assert.That(remove, Is.GreaterThan(callback));
		Assert.That(reservationCheck, Is.GreaterThan(remove));
		Assert.That(bindClaim, Is.GreaterThan(reservationCheck));
		Assert.That(recoveryHint, Is.GreaterThan(bindClaim), "actor-specific recovery is retained after either valid-claim transfer or invalid-claim release");
	}

	[Test]
	public void McvDemandCountsRegisteredSharedQueueItemsExactlyOnce()
	{
		var planner = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs")).Replace("\r\n", "\n");
		var request = planner.IndexOf("void RequestMcv(IBot bot)", StringComparison.Ordinal);
		Assert.That(request, Is.GreaterThanOrEqualTo(0));
		var start = planner.IndexOf("var queued = world.ActorsWithTrait<ProductionQueue>()", request, StringComparison.Ordinal);
		Assert.That(start, Is.GreaterThan(request));
		var end = planner.IndexOf(';', start);
		Assert.That(end, Is.GreaterThan(start));
		var count = planner.Substring(start, end - start);
		Assert.That(count, Does.Contain("tp.Actor.Owner == player && tp.Trait.Enabled"));
		Assert.That(count, Does.Contain(".SelectMany(tp => tp.Trait.AllQueued())"));
		Assert.That(count, Does.Contain(".Count(q => constructionMcvTypes.Contains(q.Item))"));
		Assert.That(count, Does.Not.Contain(".Concat("));
		Assert.That(count, Does.Not.Contain(".Distinct("), "distinct same-name items must still count separately");
		Assert.That(ExpansionPlannerBotModule.McvDue(true, 1 + 1, 3), Is.True);
		Assert.That(ExpansionPlannerBotModule.McvDue(true, 1 + 2, 3), Is.False);
	}

	[Test]
	public void QueuedMcvPathRunsOwnershipAndOrphanCleanupBeforeItsEarlyReturn()
	{
		var planner = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs")).Replace("\r\n", "\n");
		var reconcile = planner.IndexOf("ReconcileExpansionOwnership(bot);", StringComparison.Ordinal);
		var queuedReturn = planner.IndexOf("if (queued > 0)", reconcile, StringComparison.Ordinal);
		Assert.That(reconcile, Is.GreaterThan(0));
		Assert.That(queuedReturn, Is.GreaterThan(reconcile));

		var lifecycle = Source();
		var reconcileMethod = lifecycle.IndexOf("void ReconcileExpansionOwnership(IBot bot)", StringComparison.Ordinal);
		var actorCleanup = lifecycle.IndexOf("expansionMcvSites.Remove(actorId);", reconcileMethod, StringComparison.Ordinal);
		var orphanCleanup = lifecycle.IndexOf("ExpansionRequestPolicy.Orphaned(age,", reconcileMethod, StringComparison.Ordinal);
		Assert.That(actorCleanup, Is.GreaterThan(reconcileMethod));
		Assert.That(orphanCleanup, Is.GreaterThan(actorCleanup));
	}

	[Test]
	public void ActorClaimReconciliationRequiresReverseMappingAndLiveOwnedExpansionMcv()
	{
		var source = Source();
		Assert.That(source, Does.Contain("claim.Player == player && expansionMcvSites.TryGetValue(actorId, out var mappedSite)"));
		Assert.That(source, Does.Contain("mappedSite == key.Site && IsLiveOwnedExpansionMcv(actor)"));
		Assert.That(source, Does.Contain("actor.Owner == player && constructionMcvTypes.Contains(actor.Info.Name) && RoleOf(actor.Info) == McvRole.Expansion"));
		Assert.That(source, Does.Contain("if (!IsLiveOwnedExpansionMcv(mcv))"));
	}

	[Test]
	public void RecoveryHintSurvivesNoSiteRetriesButNotAcquisitionOrExplicitRelease()
	{
		var keep = true;
		for (var retry = 0; retry < 4; retry++)
			keep = ExpansionPlannerBotModule.ExpansionMcvRecoveryPolicy.KeepHint(keep, acquiredSite: false, explicitRelease: false);
		Assert.That(keep, Is.True);
		Assert.That(ExpansionPlannerBotModule.ExpansionMcvRecoveryPolicy.KeepHint(true, acquiredSite: true, explicitRelease: false), Is.False);
		Assert.That(ExpansionPlannerBotModule.ExpansionMcvRecoveryPolicy.KeepHint(false, acquiredSite: false, explicitRelease: false), Is.False);
		Assert.That(ExpansionPlannerBotModule.ExpansionMcvRecoveryPolicy.KeepHint(true, acquiredSite: false, explicitRelease: true), Is.False);

		var source = Source();
		var retryMethod = source.IndexOf("CPos? TeamClaimedMcvSite(Actor mcv, out bool tracked)", StringComparison.Ordinal);
		var acquire = source.IndexOf("bool TryAcquire(CPos candidate)", retryMethod, StringComparison.Ordinal);
		var finalReturn = source.IndexOf("return null;", source.IndexOf("TeamExpandFallback(mcv);", acquire, StringComparison.Ordinal), StringComparison.Ordinal);
		Assert.That(retryMethod, Is.GreaterThan(0));
		Assert.That(acquire, Is.GreaterThan(retryMethod));
		Assert.That(finalReturn, Is.GreaterThan(acquire));
		Assert.That(source.Substring(retryMethod, finalReturn - retryMethod), Does.Contain("expansionMcvRecoveryHints.Remove(mcv.ActorID);").And.Contain("return null;"),
			"the hint is cleared only in explicit invalid-actor cleanup or after acquisition; no-site return leaves it intact");
	}

	[Test]
	public void CrawlRechecksSavedHeadAgainstLiveOwnAndAlliedClaimsAndHonorsExpiryAndRelease()
	{
		const int now = 100;
		var head = new OpenRA.CPos(20, 30);
		Assert.That(ExpansionPlannerBotModule.ExpansionClaimReservationPolicy.ShouldReserve(
			ownerIsSelfOrAlly: true, claimantMatchesOwner: true, actorBound: false, expires: 101, now, actorIsLive: null), Is.True,
			"a saved own unbound head remains reserved while its claim is live");
		Assert.That(ExpansionPlannerBotModule.ExpansionClaimReservationPolicy.ShouldReserve(
			ownerIsSelfOrAlly: true, claimantMatchesOwner: true, actorBound: false, expires: 101, now, actorIsLive: null), Is.True,
			"an allied queued/request-bound claim remains reserved even when this planner's own expansion claim switch is off");
		Assert.That(ExpansionPlannerBotModule.TakenByMcvSite(head, new[] { head }, 0), Is.True);
		Assert.That(CrawlFieldLookahead.Eligible(hops: 2, inShortRange: false, reservedByMcv: true), Is.False,
			"restored itinerary head is revalidated against live MCV claim sites");
		Assert.That(ExpansionPlannerBotModule.ExpansionClaimReservationPolicy.ShouldReserve(
			ownerIsSelfOrAlly: true, claimantMatchesOwner: true, actorBound: false, expires: now, now, actorIsLive: null), Is.False,
			"request and unbound claims stop reserving at expiry even before registry pruning");
		Assert.That(ExpansionPlannerBotModule.ExpansionClaimReservationPolicy.ShouldReserve(
			ownerIsSelfOrAlly: false, claimantMatchesOwner: true, actorBound: true, expires: now + 1, now, actorIsLive: () => throw new AssertionException("enemy actor lookup")), Is.False,
			"enemy claims are rejected before invoking actor lookup");
		Assert.That(ExpansionPlannerBotModule.ExpansionClaimReservationPolicy.ShouldReserve(
			ownerIsSelfOrAlly: true, claimantMatchesOwner: false, actorBound: true, expires: now + 1, now, actorIsLive: () => throw new AssertionException("mismatched claimant actor lookup")), Is.False,
			"mismatched claimants are rejected before invoking actor lookup");
		var actorLookups = 0;
		Assert.That(ExpansionPlannerBotModule.ExpansionClaimReservationPolicy.ShouldReserve(
			ownerIsSelfOrAlly: true, claimantMatchesOwner: true, actorBound: true, expires: now, now,
			actorIsLive: () => { actorLookups++; return true; }), Is.True);
		Assert.That(actorLookups, Is.EqualTo(1), "a relevant actor-bound claim resolves its holder exactly once");
		Assert.That(ExpansionPlannerBotModule.ExpansionClaimReservationPolicy.ShouldReserve(
			ownerIsSelfOrAlly: true, claimantMatchesOwner: true, actorBound: true, expires: now + 1, now, actorIsLive: null), Is.False,
			"a released/dead actor claim no longer reserves");
		Assert.That(ExpansionPlannerBotModule.TakenByMcvSite(head, Array.Empty<OpenRA.CPos>(), 0), Is.False,
			"removing the claim releases the site");

		var planner = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs")).Replace("\r\n", "\n");
		var reservation = planner.Substring(planner.IndexOf("bool CrawlDestinationReserved(CPos center", StringComparison.Ordinal),
			planner.IndexOf("bool IsShortCrawlField", planner.IndexOf("bool CrawlDestinationReserved(CPos center", StringComparison.Ordinal), StringComparison.Ordinal)
			- planner.IndexOf("bool CrawlDestinationReserved(CPos center", StringComparison.Ordinal));
		Assert.That(reservation, Does.Contain("CrawlFieldLookaheadOn && TakenByMcvSite(center"), "claim consideration follows the local crawl feature gate");
		Assert.That(reservation, Does.Not.Contain("RecoveryHints"));
		var revalidate = planner.Substring(planner.IndexOf("bool CrawlLookaheadEligible", StringComparison.Ordinal),
			planner.IndexOf("FieldScore? ChooseTarget", StringComparison.Ordinal)
			- planner.IndexOf("bool CrawlLookaheadEligible", StringComparison.Ordinal));
		Assert.That(revalidate, Does.Contain("CrawlDestinationReserved(field.Center, teamClaimCenters)"),
			"normal post-restore replan rechecks the itinerary head against current claims");
		var restoreStart = planner.IndexOf("void RestoreCrawlLookaheadWhenReady()", StringComparison.Ordinal);
		var restoreEnd = planner.IndexOf("bool CrawlRefineryWaitParked", restoreStart, StringComparison.Ordinal);
		Assert.That(planner.Substring(restoreStart, restoreEnd - restoreStart), Does.Contain("crawlItinerary = itinerary"));

		var chooseStart = planner.IndexOf("FieldScore? ChooseTarget(List<FieldScore> scores)", StringComparison.Ordinal);
		var chooseEnd = planner.IndexOf("FieldScore? ActiveCrawlField()", chooseStart, StringComparison.Ordinal);
		var choose = planner.Substring(chooseStart, chooseEnd - chooseStart);
		Assert.That(choose.Split("LiveExpansionClaimCenters()", StringSplitOptions.None).Length - 1, Is.EqualTo(1),
			"candidate filtering takes exactly one claim snapshot");
		Assert.That(choose, Does.Contain("CrawlLookaheadEligible(f, yards, teamClaimCenters)"));
		var updateStart = planner.IndexOf("void UpdateCrawlWant(", StringComparison.Ordinal);
		var freshRevalidation = planner.IndexOf("CrawlLookaheadEligible(proposed)", updateStart, StringComparison.Ordinal);
		Assert.That(freshRevalidation, Is.GreaterThan(updateStart), "spending revalidation does not reuse a stale ranking snapshot");

		var liveClaimsStart = planner.IndexOf("CPos[] LiveExpansionClaimCenters()", StringComparison.Ordinal);
		var liveClaimsEnd = planner.IndexOf("bool IsShortCrawlField", liveClaimsStart, StringComparison.Ordinal);
		var liveClaims = planner.Substring(liveClaimsStart, liveClaimsEnd - liveClaimsStart);
		Assert.That(liveClaims, Does.Contain("ExpansionClaims.Claims"));
		Assert.That(liveClaims, Does.Contain("claim.Expires, now"));
		Assert.That(liveClaims, Does.Contain("key.Owner.IsAlliedWith(player)"));
		Assert.That(liveClaims, Does.Not.Contain("ExpansionClaimOn"), "allied claims are observed regardless of this planner's claim feature setting");
		Assert.That(liveClaims, Does.Not.Contain("RequestId"), "both unbound and request-bound claims are considered");
		Assert.That(liveClaims, Does.Not.Contain("McvReservationCenters"));
		Assert.That(liveClaims, Does.Not.Contain("ActiveMcvReservationCenters"));
		Assert.That(liveClaims, Does.Not.Contain("ActiveCrawlField"));
		Assert.That(liveClaims, Does.Not.Contain("RecoveryHints"));
		Assert.That(liveClaims.IndexOf("if (!ownerIsSelfOrAlly || claim.Player != key.Owner)", StringComparison.Ordinal), Is.LessThan(liveClaims.IndexOf("world.GetActorById", StringComparison.Ordinal)),
			"owner/claimant filtering precedes live actor lookup");
	}

	[Test]
	public void ConcurrentClaimBlocksRetryWithoutMakingItsHintAReservation()
	{
		Assert.That(ExpansionPlannerBotModule.ExpansionMcvRecoveryPolicy.MayAcquireSite(siteLegal: true, claimAvailable: false, noConflictingAllyClaim: true), Is.False);
		Assert.That(ExpansionPlannerBotModule.ExpansionMcvRecoveryPolicy.MayAcquireSite(siteLegal: true, claimAvailable: true, noConflictingAllyClaim: false), Is.False,
			"an own unbound claim does not override an allied claim restored at the same site");
		Assert.That(ExpansionPlannerBotModule.ExpansionMcvRecoveryPolicy.MayAcquireSite(siteLegal: true, claimAvailable: true, noConflictingAllyClaim: true), Is.True);
		Assert.That(ExpansionPlannerBotModule.ExpansionMcvRecoveryPolicy.KeepHint(true, acquiredSite: false, explicitRelease: false), Is.True);

		var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs")).Replace("\r\n", "\n");
		var reservations = source.Substring(source.IndexOf("bool CrawlDestinationReserved(CPos center", StringComparison.Ordinal),
			source.IndexOf("bool IsShortCrawlField", source.IndexOf("bool CrawlDestinationReserved(CPos center", StringComparison.Ordinal), StringComparison.Ordinal)
			- source.IndexOf("bool CrawlDestinationReserved(CPos center", StringComparison.Ordinal));
		var active = source.Substring(source.IndexOf("CPos[] ActiveMcvReservationCenters", StringComparison.Ordinal),
			source.IndexOf("bool ActiveMcvSiteReserved", source.IndexOf("CPos[] ActiveMcvReservationCenters", StringComparison.Ordinal), StringComparison.Ordinal)
			- source.IndexOf("CPos[] ActiveMcvReservationCenters", StringComparison.Ordinal));
		Assert.That(reservations, Does.Not.Contain("expansionMcvRecoveryHints"));
		Assert.That(active, Does.Not.Contain("expansionMcvRecoveryHints"));
		Assert.That(active, Does.Contain("foreach (var (id, center) in expansionMcvSites)"));

		var lifecycle = Source();
		Assert.That(lifecycle, Does.Contain("ExpansionSave.RestoreMcvSiteMappings(state, expansionMcvSites, expansionMcvRecoveryHints);"));
		Assert.That(lifecycle, Does.Contain("var noConflictingAlly = !ConflictingAllyClaim(registry, candidate);"));
		Assert.That(lifecycle, Does.Contain("expansionMcvRecoveryHints[produced.ActorID] = site;"));
		Assert.That(lifecycle, Does.Contain("if (HasExactActorClaim(mcv, state.Claims))"));
		Assert.That(lifecycle, Does.Contain("recoveryHints[hint.ActorId] = hint.Site.ToCell();"));
	}

		[Test]
		public void ARecoveryOrBootstrapMcvWithNoLiveYardNeverBinds()
		{
			Assert.That(ExpansionPlannerBotModule.ExpansionRequestBinder.Match(Queue(), "mcv", 12u, false), Is.EqualTo(-1));
		}

		[Test]
		public void ATypeWithNoRequestAndAnEmptyQueueNeverBind()
		{
			Assert.That(ExpansionPlannerBotModule.ExpansionRequestBinder.Match(Queue(), "harvester", 12u, true), Is.EqualTo(-1));
			Assert.That(ExpansionPlannerBotModule.ExpansionRequestBinder.Match([], "mcv", 12u, true), Is.EqualTo(-1));
			Assert.That(ExpansionPlannerBotModule.ExpansionRequestBinder.Match(Queue(), null, 12u, true), Is.EqualTo(-1));
		}

		[Test]
		public void ARequestThatDidNotLandIsNeverCommitted()
		{
			Assert.That(ExpansionPlannerBotModule.ExpansionRequestPolicy.ShouldCommit(0), Is.False, "not on the builder's books: no pending entry");
			Assert.That(ExpansionPlannerBotModule.ExpansionRequestPolicy.ShouldCommit(1), Is.True);
		}

		[Test]
		public void APendingRequestWithNoIntentAndNothingQueuedIsDroppedAfterOneEpoch()
		{
			Assert.That(ExpansionPlannerBotModule.ExpansionRequestPolicy.Orphaned(249, false, false), Is.False, "grace: the intent may still be turning into a queue item");
			Assert.That(ExpansionPlannerBotModule.ExpansionRequestPolicy.Orphaned(250, false, false), Is.True);
			Assert.That(ExpansionPlannerBotModule.ExpansionRequestPolicy.Orphaned(2000, true, false), Is.False, "intent still live");
			Assert.That(ExpansionPlannerBotModule.ExpansionRequestPolicy.Orphaned(2000, false, true), Is.False, "being built");
		}

		[Test]
		public void TheClaimIsCommittedOnlyAfterTheProductionRequestAndOnlyWhenItLanded()
		{
			var planner = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs")).Replace("\r\n", "\n");
			var request = planner.IndexOf("unitBuilder.RequestUnitProduction(bot, mcvType);", StringComparison.Ordinal);
			var commit = planner.IndexOf("CommitExpansionRequest(mcvType, selectedSite, selectedClaim, requestId);", StringComparison.Ordinal);
			Assert.That(request, Is.GreaterThan(0));
			Assert.That(commit, Is.GreaterThan(request), "request first, commit after");
			Assert.That(planner, Does.Contain("requestId != 0 && ExpansionRequestPolicy.ShouldCommit(unitBuilder.RequestedProductionCount(bot, mcvType))"));
			Assert.That(Source(), Does.Contain("ExpansionRequestPolicy.Orphaned(age,"));
		}

		[Test]
		public void TheWiringSavesOnAnySwitchBindsOnlyThroughTheBinderAndRaisesNoRequestWithoutAYard()
		{
			var code = Source();
			Assert.That(code, Does.Contain("if (crawlSave != null)\n\t\t\t\tnodes.Add(new MiniYamlNode(CrawlLookaheadSaveKey, crawlSave));"));
			Assert.That(code, Does.Contain("if (!ExpansionAtlasOn)\n\t\t\t\treturn nodes.Count == 0 ? null : nodes;"));
			var atlasGate = code.IndexOf("if (!ExpansionAtlasOn)\n\t\t\t\treturn nodes.Count == 0 ? null : nodes;", StringComparison.Ordinal);
			var expansionSave = code.IndexOf("nodes.Add(new MiniYamlNode(ExpansionSaveKey, ExpansionSave.Encode(state)));", StringComparison.Ordinal);
			Assert.That(atlasGate, Is.GreaterThan(0));
			Assert.That(expansionSave, Is.GreaterThan(atlasGate), "expansion save remains behind the atlas gate");
			Assert.That(code, Does.Contain("ExpansionRequestBinder.Match(expansionPending, produced.Info.Name, producer.ActorID, HasLiveConstructionYard())"));
			Assert.That(code, Does.Contain("if (!HasLiveConstructionYard())\n\t\t\t\treturn false;"));
			Assert.That(code, Does.Contain("registry.Epoch = Math.Max(registry.Epoch, state.Epoch);"));
			Assert.That(code, Does.Not.Contain("expansionPendingSite"));
		}
	}
}
