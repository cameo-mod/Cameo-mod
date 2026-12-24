#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class RefinerySiteReleaseCertificateTest
	{
		const string Modules = "OpenRA.Mods.CA/Traits/BotModules/";
		const string Logic = Modules + "BotModuleLogic/";

		static string Read(string relative)
		{
			var root = new DirectoryInfo(AppContext.BaseDirectory);
			while (root != null && !File.Exists(Path.Combine(root.FullName, "mod.config")))
				root = root.Parent;

			Assert.That(root, Is.Not.Null);
			return File.ReadAllText(Path.Combine(root.FullName, relative));
		}

		[Test]
		public void LearnedHoldRetainsItsPriorAndBounds()
		{
			Assert.That(RefineryLearn.Resolve(null, RefinerySiteSearch.SitelessHoldKnob, RefinerySiteSearch.SitelessHoldPrior,
				RefinerySiteSearch.MinSitelessHold, RefinerySiteSearch.MaxSitelessHold), Is.EqualTo(250));
			Assert.That(RefinerySiteSearch.MinSitelessHold, Is.GreaterThan(0));
			Assert.That(RefinerySiteSearch.MaxSitelessHold, Is.GreaterThan(RefinerySiteSearch.SitelessHoldPrior));
		}

		[TestCase(1, true, true, true)]
		[TestCase(2, false, true, false)]
		[TestCase(2, true, true, false)]
		[TestCase(1, false, true, false)]
		[TestCase(1, true, false, false)]
		public void CertificateCancelBindsExactlyOneEnabledOccurrence(int sameName, bool intended, bool enabled, bool allowed)
		{
			Assert.That(BaseBuilderQueueEvalCA.CancelOrderTargetsIntended(sameName, intended, enabled), Is.EqualTo(allowed));
		}

		[Test]
		public void ACompletePreferenceMissReleasesBeforeTheWindowAndTheNativePassFindsTheOnlyLegalCell()
		{
			var domain = new[] { new PlaceAnywhereCA.Rect(0, 0, 4, 1) };
			var onlyLegalCell = new CPos(3, 0);
			bool EngineLegal(CPos c) => c == onlyLegalCell;
			var preference = PlaceAnywhereCA.Scan(domain, default, 4, null, c => c.X < 2 && EngineLegal(c));
			Assert.That(preference.Found, Is.Null);
			Assert.That(RefinerySiteSearchLogic.ReleaseToPlaceAnywhere(1, 250, false), Is.False);
			Assert.That(RefinerySiteSearchLogic.ReleaseToPlaceAnywhere(1, 250, preference.Complete), Is.True);
			Assert.That(RefinerySiteSearchLogic.ReleaseToPlaceAnywhere(250, 250, false), Is.True);

			var first = PlaceAnywhereCA.Scan(domain, default, 2, null, EngineLegal);
			Assert.That(first.Complete, Is.False);
			Assert.That(first.Found, Is.Null);
			var next = PlaceAnywhereCA.Scan(domain, first.Next, 2, null, EngineLegal);
			Assert.That(next.Found, Is.EqualTo(onlyLegalCell));
		}

		[TestCase(false)]
		[TestCase(true)]
		public void TheFinalPassFindsTheSoleAdjacentOrForwardCell(bool fragile)
		{
			var domain = new[] { new PlaceAnywhereCA.Rect(0, 0, 5, 1) };
			var center = new CPos(2, 0);
			var enemy = new CPos(4, 0);
			var adjacent = new CPos(3, 0);
			var sole = fragile ? adjacent : center;
			bool EngineLegal(CPos c) => c == sole;
			bool HasGap(CPos c) => PlaceGapCA.RingFree(new[] { c }, PlaceGapCA.MinGapCells, p => p == adjacent);

			var preferred = PlaceAnywhereCA.Scan(domain, default, 5, null, c => EngineLegal(c)
				&& HasGap(c) && (!fragile || PlaceGapCA.IsRear(c, center, enemy)));
			Assert.That(preferred.Complete, Is.True);
			Assert.That(preferred.Found, Is.Null);

			if (fragile)
			{
				var rear = PlaceAnywhereCA.Scan(domain, default, 5, null, c => EngineLegal(c) && PlaceGapCA.IsRear(c, center, enemy));
				Assert.That(rear.Complete, Is.True);
				Assert.That(rear.Found, Is.Null);
			}

			var final = PlaceAnywhereCA.Scan(domain, default, 5, null, EngineLegal);
			Assert.That(final.Found, Is.EqualTo(sole));
		}

		[Test]
		public void AReleasedItemBypassesTheQueuePreferencePathWithoutCancelling()
		{
			var search = Read(Logic + "RefinerySiteSearch.cs");
			var queue = Read(Logic + "BaseBuilderQueueManagerCA.cs");
			var anywhere = Read(Logic + "BaseBuilderQueueManagerCA.PlaceAnywhere01.cs");
			Assert.That(search, Does.Contain("released.TryGetValue(item, out _)"));
			Assert.That(search, Does.Not.Contain("qm.EpisodeCertifiedCancel("));
			Assert.That(queue, Does.Contain("return PlaceReleasedRefinery(bot, queue, currentBuilding);"));
			Assert.That(anywhere, Does.Contain("EmitEpisodePlacement(bot, queue, item, site, null, null, RefineryPlacedVia.None"));
			Assert.That(anywhere, Does.Contain("bool Legal(CPos cell) => EngineLegal(cell, actorInfo, bi, producer) && !baseBuilder.PlacementMasked(item.Item, cell)\n\t\t\t\t&& FragileRearWideAllows(item, actorInfo, cell);"));
			Assert.That(anywhere, Does.Contain("PlaceAnywhereReset();\n\t\t\tNoteRefineryGapPhase(null);\n\t\t\tdefenseMaskActive = false;"), "a released refinery is no defence, so it has no planned cells to avoid");
			var start = anywhere.IndexOf("bool PlaceReleasedRefinery", StringComparison.Ordinal);
			var end = anywhere.IndexOf("// The engine's part of a PlaceAnywhere cell test", start, StringComparison.Ordinal);
			var released = anywhere.Substring(start, end - start);
			Assert.That(released, Does.Contain("var step = fallbackOn"));
			Assert.That(released, Does.Not.Contain("objectivePlan"), "a released refinery passes no objective plan, so the crawl test never blocks it");
			Assert.That(released, Does.Contain("budgetMultiplier: RefineryGapDeadlineCA.WholeAreaBudgetMultiplier"));
			Assert.That(anywhere, Does.Contain("KeepPendingAnywhere(queue, item, BuildingType.Refinery, refineryReleased: true);"));
			var lane = Read(Logic + "BaseBuilderQueueManagerCA.PerfBbLaneC.cs");
			Assert.That(lane, Does.Contain("active = PlaceReleasedRefinery(bot, queue, entry.Item);"));
		}
	}
}
