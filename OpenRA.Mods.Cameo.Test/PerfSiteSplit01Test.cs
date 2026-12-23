#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
#if CAMEO_DEV_LOGGING
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;
#endif

namespace OpenRA.Mods.Cameo.Test
{
	// PERF-SITE-SPLIT-01: the scan for legal cells and the front/back ranking of them are timed apart, in the DEV build only and without a change to the pick.
	[TestFixture]
	public sealed class PerfSiteSplit01Test
	{
		const string Dir = "mods/CA/Traits/BotModules/BotModuleLogic/";

		static string Source(string file) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", Dir + file)).Replace("\r\n", "\n");

		[Test]
		public void TheScanAndBothRankingsAreTimedAndTheCallsAreUnchanged()
		{
			var q = Source("BaseBuilderQueueManagerCA.cs");
			Assert.That(q, Does.Contain("BbSitePart.Scan);\n\t\t\tvar siteCells = 0;\n#endif\n\t\t\tvar ownBuildingBuffer = "));
			Assert.That(q, Does.Contain("BbSitePart.Rank);\n#endif\n\t\t\t\t\t\tvar pick = frontBack.ChooseCell(cls, actorInfo, baseCenter, AdvisorLegalCells("));
			Assert.That(q, Does.Contain("BbSitePart.Rank);\n#endif\n\t\t\t\t\t\t\tvar pick = demandFrontBack.ChooseCell(FrontBackClass.Defence, actorInfo, outpost,"));
			Assert.That(Regex.Matches(q, @"\.ChooseCell\((cls|FrontBackClass\.)").Count, Is.EqualTo(2), "every front/back ranking of the site search is timed");
		}

		[Test]
		public void AReleaseBuildCompilesNoneOfIt()
		{
			var release = Regex.Replace(Source("BaseBuilderQueueManagerCA.cs"), @"#if CAMEO_DEV_LOGGING\n.*?#endif\n", "", RegexOptions.Singleline);
			Assert.That(release, Does.Not.Contain("BbSite"));
			Assert.That(release, Does.Not.Contain("siteCells"));
			Assert.That(Source("BaseBuilderBotModuleCA.BbSiteSplit.cs"), Does.Contain("#endregion\n\n#if CAMEO_DEV_LOGGING\n").And.EndWith("}\n#endif\n"));
		}

#if CAMEO_DEV_LOGGING
		static void Spin(long ticks)
		{
			var end = DevCheckClock.Now() + ticks;
			while (DevCheckClock.Now() < end)
			{
			}
		}

		[Test]
		public void AScanInsideARankingIsNotCountedTwice()
		{
			var probe = new BbSpikeVisitProbe(null, 0, 1);
			probe.Begin(true);
			Assert.That(probe.OpenVisit(1, "Building"), Is.True);
			var part = System.Diagnostics.Stopwatch.Frequency / 1000;
			var start = DevCheckClock.Now();
			using (BbSiteScope.Open(probe, BbSitePart.Rank))
			{
				using (BbSiteScope.Open(probe, BbSitePart.Scan))
				{
					Spin(part);
					probe.SiteCells(7, 3);
				}

				Spin(part);
			}

			var wall = DevCheckClock.Now() - start;
			var site = probe.SiteOf(0);
			Assert.That(site.ScanTicks, Is.GreaterThanOrEqualTo(part));
			Assert.That(site.RankTicks, Is.GreaterThanOrEqualTo(part));
			Assert.That(site.ScanTicks + site.RankTicks, Is.LessThanOrEqualTo(wall));
			Assert.That((site.Scans, site.Cells, site.Legal), Is.EqualTo((1, 7, 3)));
			probe.CloseVisit();
		}

		[Test]
		public void NothingIsCountedOutsideAQueueVisitAndANewVisitStartsAtZero()
		{
			var probe = new BbSpikeVisitProbe(null, 0, 1);
			probe.Begin(true);
			using (BbSiteScope.Open(probe, BbSitePart.Scan))
				probe.SiteCells(5, 5);

			Assert.That(probe.OpenVisit(1, "Building"), Is.True);
			Assert.That(probe.SiteOf(0), Is.EqualTo((0L, 0L, 0, 0, 0)));
			probe.CloseVisit();
		}
#endif
	}
}
