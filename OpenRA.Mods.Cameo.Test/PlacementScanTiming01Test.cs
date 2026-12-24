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
	// PLACEMENT-SCAN-TIMING-01: the unnamed parts of a slow queue visit get their own row (part=place), in the DEV build only and without a change to any choice.
	[TestFixture]
	public sealed class PlacementScanTiming01Test
	{
		const string Dir = "mods/CA/Traits/BotModules/BotModuleLogic/";

		static string Source(string file) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", Dir + file)).Replace("\r\n", "\n");

		[TestCase("BaseBuilderQueueManagerCA.cs", "Support", "SupportFocus", "FindPos", "DefenceAdvisor")]
		[TestCase("BaseBuilderQueueManagerCA.FragileRearReal01.cs", "FragileRear")]
		[TestCase("BaseBuilderQueueManagerCA.Pipeline01.cs", "SnapshotValues", "SnapshotPower", "ObserverSkips", "ObserverDecide")]
		[TestCase("BaseBuilderQueueManagerCA.RollBuildable01.cs", "ObserverRoll")]
		public void EveryPartIsTimedOnceAndAReleaseBuildCompilesNoneOfIt(string file, params string[] parts)
		{
			var source = Source(file);
			foreach (var part in parts)
				Assert.That(Regex.Matches(source, $@"BbPlacePart\.{part}\);").Count, Is.EqualTo(1), part);

			var release = Regex.Replace(source, @"#if CAMEO_DEV_LOGGING\n.*?#endif\n", "", RegexOptions.Singleline);
			Assert.That(release, Does.Not.Contain("BbPlace").And.Not.Contain("bbPlace").And.Not.Contain("PlaceMark").And.Not.Contain("ScanCounts"));
			Assert.That(release, Does.Not.Contain("scanWalked").And.Not.Contain("scanBaseAsked").And.Not.Contain("scanGapAsked"));
			Assert.That(Source("BaseBuilderBotModuleCA.BbPlaceSplit.cs"), Does.Contain("#endregion\n\n#if CAMEO_DEV_LOGGING\n").And.EndWith("}\n#endif\n"));
		}

		[Test]
		public void TheWalkedCellIsCountedBeforeTheNarrowScanSkipsIt()
		{
			var q = Source("BaseBuilderQueueManagerCA.cs");
			Assert.That(q, Does.Contain("\t\t\t\tscanWalked++;\n#endif\n\t\t\t\tif (narrow != null)\n"));
		}

#if CAMEO_DEV_LOGGING
		static readonly long Part = System.Diagnostics.Stopwatch.Frequency / 1000;

		static void Spin(long ticks)
		{
			var end = DevCheckClock.Now() + ticks;
			while (DevCheckClock.Now() < end)
			{
			}
		}

		static BbSpikeVisitProbe Opened()
		{
			var probe = new BbSpikeVisitProbe(null, 0, 1);
			probe.Begin(true);
			Assert.That(probe.OpenVisit(1, "Defense"), Is.True);
			return probe;
		}

		[Test]
		public void ANestedPartIsTakenOutOfTheOuterOneAndOnlyTheFirstScanIsTheFirst()
		{
			var probe = Opened();
			var start = DevCheckClock.Now();
			using (BbPlaceScope.Open(probe, BbPlacePart.Support))
			{
				using (BbPlaceScope.Open(probe, BbPlacePart.SupportFocus))
					Spin(3 * Part);

				using (BbSiteScope.Open(probe, BbSitePart.Scan))
				{
					Spin(Part);
					probe.ScanCounts(40, 7, 3);
				}

				using (BbSiteScope.Open(probe, BbSitePart.Scan))
				{
					Spin(2 * Part);
					probe.ScanCounts(60, 5, 2);
				}
			}

			using (BbSiteScope.Open(probe, BbSitePart.Scan))
				Spin(Part);

			probe.CloseVisit();
			var wall = BbSpikeVisitProbe.Microseconds(DevCheckClock.Now() - start);
			var row = probe.PlaceOf(0, 500, 1, wall);
			Assert.That(row.FocusUs, Is.GreaterThanOrEqualTo(2999));
			Assert.That(row.SupportUs, Is.GreaterThanOrEqualTo(2999));
			Assert.That(row.FocusUs + row.SupportUs, Is.LessThanOrEqualTo(wall));
			Assert.That(row.FirstScanUs, Is.GreaterThanOrEqualTo(999));
			Assert.That(row.FirstScanUs + 2999, Is.LessThanOrEqualTo(wall), "the second and the third scan are not in it");
			Assert.That((row.SupportScans, row.Walked, row.BaseAsked, row.GapAsked), Is.EqualTo((2, 100, 12, 5)), "the third scan is not one of the turret choice");
			Assert.That((row.Tick, row.Producer, row.Category, row.Sweep), Is.EqualTo((500, 1u, "Defense", 1)));
			Assert.That(row.JitUs, Is.GreaterThanOrEqualTo(0));
			Assert.That(row.JitMethods, Is.GreaterThanOrEqualTo(0));
		}

		[Test]
		public void AMarkMovesTheClockAndTheScopeStillEndsWhereItBegan()
		{
			var probe = Opened();
			using (BbPlaceScope.Open(probe, BbPlacePart.SnapshotValues))
			{
				Spin(Part);
				Assert.That(probe.PlaceMark(BbPlacePart.SnapshotRules), Is.EqualTo(BbPlacePart.SnapshotValues));
				using (BbPlaceScope.Open(probe, BbPlacePart.SnapshotPower))
					Spin(Part);

				Spin(Part);
			}

			Assert.That(probe.PlaceMark(BbPlacePart.None), Is.EqualTo(BbPlacePart.None));
			probe.CloseVisit();
			var row = probe.PlaceOf(0, 500, 0, 0);
			Assert.That(row.SnapValuesUs, Is.GreaterThanOrEqualTo(999));
			Assert.That(row.SnapRulesUs, Is.GreaterThanOrEqualTo(999));
			Assert.That(row.SnapPowerUs, Is.GreaterThanOrEqualTo(999));
		}

		[Test]
		public void NothingIsCountedOutsideAQueueVisitAndANewVisitStartsAtZero()
		{
			var probe = new BbSpikeVisitProbe(null, 0, 1);
			probe.Begin(true);
			using (BbPlaceScope.Open(probe, BbPlacePart.FindPos))
			using (BbSiteScope.Open(probe, BbSitePart.Scan))
				probe.ScanCounts(5, 5, 5);

			using (BbPlaceScope.Open(null, BbPlacePart.FindPos))
				Assert.That(probe.OpenVisit(1, "Defense"), Is.True);

			probe.CloseVisit();
			var row = probe.PlaceOf(0, 500, 0, 0);
			Assert.That((row.FindPosUs, row.FirstScanUs, row.SupportScans, row.Walked, row.BaseAsked, row.GapAsked), Is.EqualTo((0L, 0L, 0, 0, 0, 0)));
		}
#endif
	}
}
