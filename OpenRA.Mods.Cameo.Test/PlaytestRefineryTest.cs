#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class PlaytestRefineryTest
	{
#if !CAMEO_DEV_TEST_COMPILE
		[Test]
		public void FirstSweepIsIndependentOfReadyAndBoundedToObservedEpisode()
		{
			var tracker = new BotQueueEpisodeTracker();
			var item = new object();
			Assert.That(tracker.FirstRefinerySweep(item), Is.False);
			tracker.BeginEpisode(item);
			Assert.That(tracker.AnnounceReady(item), Is.True);
			Assert.That(tracker.FirstRefinerySweep(item), Is.True);
			Assert.That(tracker.FirstRefinerySweep(item), Is.False);
			tracker.EndEpisode(item);
			Assert.That(tracker.FirstRefinerySweep(item), Is.False);
			tracker.BeginEpisode(item);
			Assert.That(tracker.FirstRefinerySweep(item), Is.True);
		}
#endif

		[Test]
		public void MobileRefinerySuppliesItsOwnExpansionButConstructionVehicleDoesNot()
		{
			static TransformsInfo Into(string target)
			{
				var info = new TransformsInfo();
				typeof(TransformsInfo).GetField(nameof(TransformsInfo.IntoActor)).SetValue(info, target);
				return info;
			}

			var actors = new Dictionary<string, ActorInfo>
			{
				["refinery"] = new ActorInfo("refinery", new BuildingInfo(), new RefineryInfo()),
				["yard"] = new ActorInfo("yard", new BuildingInfo(), Into("refinery"))
			};

			bool SuppliesRefinery(ActorInfo actor) => BaseBuilderBotModuleCA.DeploysAsRefinery(actor, actors);

			Assert.That(SuppliesRefinery(new ActorInfo("miner", Into("refinery"))), Is.True);
			Assert.That(SuppliesRefinery(new ActorInfo("mcv", Into("yard"))), Is.False);
			Assert.That(SuppliesRefinery(actors["yard"]), Is.False);
			Assert.That(SuppliesRefinery(new ActorInfo("mixed", Into("refinery"), Into("yard"))), Is.False);
			Assert.That(SuppliesRefinery(new ActorInfo("unknown", Into("missing"))), Is.False);
			Assert.That(SuppliesRefinery(new ActorInfo("plain", new MobileInfo())), Is.False);
		}

		[Test]
		public void SameFootprintCanChangeClaimWithoutStealingAnotherSearchesField()
		{
			var owners = new Dictionary<CPos, long>();
			var home = new CPos(5, 6);
			var expansion = new CPos(8, 6);
			CPos? first = null;
			CPos? second = null;
			RefinerySiteSearchLogic.UpdateAnchor(owners, 1, ref first, home);
			RefinerySiteSearchLogic.UpdateAnchor(owners, 1, ref first, expansion);
			Assert.That(owners.ContainsKey(home), Is.False);
			Assert.That(owners[expansion], Is.EqualTo(1));

			RefinerySiteSearchLogic.UpdateAnchor(owners, 2, ref second, expansion);
			Assert.That(second, Is.Null);
			Assert.That(owners[expansion], Is.EqualTo(1));
			RefinerySiteSearchLogic.UpdateAnchor(owners, 1, ref first, null);
			RefinerySiteSearchLogic.UpdateAnchor(owners, 2, ref second, expansion);
			Assert.That(owners[expansion], Is.EqualTo(2));
			RefinerySiteSearchLogic.UpdateAnchor(owners, 2, ref second, null);
			Assert.That(owners, Is.Empty);
		}

#if CAMEO_DEV_LOGGING
		[Test]
		public void RejectionCountsKeepRepeatedChecksSeparateFromSuccessfulSites()
		{
			var counts = new RefinerySiteSearch.RejectionCounts();
			counts.Count(BaseBuilderQueueEvalCA.SiteVerdict.Legal);
			counts.Count(BaseBuilderQueueEvalCA.SiteVerdict.Range);
			counts.Count(BaseBuilderQueueEvalCA.SiteVerdict.Range);
			counts.Count(BaseBuilderQueueEvalCA.SiteVerdict.Dock);
			counts.Count(BaseBuilderQueueEvalCA.SiteVerdict.Reserved);
			var json = counts.Append(BotDecisionLine.Begin("decision", 1097)).Build();
			Assert.That(json, Does.Contain("\"reject_footprint\":0,\"reject_range\":2,\"reject_dock\":1,\"reject_reserved\":1"));
		}

		[TestCase(null, false, false)]
		[TestCase(1097, true, false)]
		[TestCase(1097, false, true)]
		public void NonHoldsDoNotConsumeSample(int? ready, bool cancelled, bool outstanding)
		{
			var next = 0;
			Assert.That(RefinerySiteSearch.TakeHoldSample(1097, ready, cancelled, outstanding, ref next), Is.False);
			Assert.That(next, Is.Zero);
		}

		[Test]
		public void ReadyHoldsSampleImmediatelyAndIndependentlyPerSearch()
		{
			var next = 0;
			var other = 0;
			Assert.That(RefinerySiteSearch.TakeHoldSample(1097, 1097, false, false, ref next), Is.True);
			Assert.That(RefinerySiteSearch.TakeHoldSample(1098, 1098, false, false, ref other), Is.True);
			Assert.That(RefinerySiteSearch.TakeHoldSample(1346, 1097, false, false, ref next), Is.False);
			Assert.That(RefinerySiteSearch.TakeHoldSample(1347, 1097, false, false, ref next), Is.True);
			Assert.That(RefinerySiteSearch.TakeHoldSample(1347, 1098, false, false, ref other), Is.False);
		}
#endif

		[Test]
		public void NewFieldDisplacesHomeAndUnclaimedPrefetch()
		{
			var home = new CPos(82, 24);
			var field = new CPos(57, 22);
			Assert.That(RefinerySiteSearchLogic.RefreshForAnchor(field, home, null), Is.True);
			Assert.That(RefinerySiteSearchLogic.RefreshForAnchor(field, null, null), Is.True);
			Assert.That(RefinerySiteSearchLogic.RefreshForAnchor(field, field, null), Is.False);
			Assert.That(RefinerySiteSearchLogic.RefreshForAnchor(field, home, home), Is.True);
			Assert.That(RefinerySiteSearchLogic.RefreshForAnchor(null, field, field), Is.True);
			Assert.That(RefinerySiteSearchLogic.RefreshForAnchor(field, home, field, true), Is.True);
			Assert.That(RefinerySiteSearchLogic.RefreshForAnchor(field, home, field), Is.False);
			Assert.That(RefinerySiteSearchLogic.RefreshForAnchor(null, home, null), Is.False);
		}

		[TestCase(1, 2, 349, true)]
		[TestCase(1, 2, 1097, false)]
		[TestCase(0, 1, 349, false)]
		[TestCase(1, 3, 349, false)]
		[TestCase(1, int.MaxValue, 349, false)]
		public void OnlyCachedNearFieldRanksNeedRechecking(int siteClass, int gap, int foundTick, bool expected)
		{
			var score = new RefinerySiteScore(siteClass, 0, gap, 0, 15, 43);
			Assert.That(RefinerySiteSearchLogic.NeedsGapCheck(score, foundTick, 1097), Is.EqualTo(expected));
		}

		[Test]
		public void RandomSitesRequireNearbyResources()
		{
			Assert.That(RefinerySiteSearchLogic.AdmitSample(1), Is.True);
			Assert.That(RefinerySiteSearchLogic.AdmitSample(2), Is.True);
			Assert.That(RefinerySiteSearchLogic.AdmitSample(3), Is.False);
			Assert.That(RefinerySiteSearchLogic.AdmitSample(int.MaxValue), Is.False);
		}
	}
}
