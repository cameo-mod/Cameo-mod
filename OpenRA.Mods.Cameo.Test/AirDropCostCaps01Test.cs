#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class AirDropCostCaps01Test
	{
		[Test]
		public void PartySharesOneAllowanceAndResumes()
		{
			var seat = new DropProbeBudget();
			var done = 0;
			for (var tick = 30; tick <= 32; tick++)
			{
				while (done < 9 && seat.Take(tick))
					done++;
				if (tick < 32)
				{
					Assert.That(done, Is.EqualTo((tick - 29) * DropProbeBudget.Limit));
					Assert.That(seat.Take(tick), Is.False);
				}
			}

			Assert.That(done, Is.EqualTo(9));
			Assert.That(new DropProbeBudget().Take(30), Is.True);
		}

		[Test]
		public void ExactRadiusAcrossRegionEdgesAndConservativeOverflow()
		{
			var index = new DropAirIndex();
			var zones = new List<(CPos Cell, int Range)> { (new CPos(7, 0), 2) };
			index.Prepare(zones);
			Assert.That(index.Threat(new CPos(9, 0)), Is.True);
			Assert.That(index.Threat(new CPos(9, 1)), Is.False);
			Assert.That(index.Threat(new CPos(7, -2)), Is.True);
			while (zones.Count < DropAirIndex.Limit)
				zones.Add(zones[0]);
			index.Prepare(zones);
			Assert.That(index.Threat(new CPos(15, 7)), Is.False);
			zones.Add(zones[0]);
			index.Prepare(zones);
			Assert.That(index.Threat(new CPos(15, 7)), Is.True);
			Assert.That(index.Threat(new CPos(16, 7)), Is.False);
			zones.Clear();
			index.Prepare(zones);
			Assert.That(index.Threat(new CPos(7, 0)), Is.False);
		}

		[TestCase(true, false, "no_weak_target", true)]
		[TestCase(true, false, "no_safe_shared_route", true)]
		[TestCase(false, false, "no_weak_target", false)]
		[TestCase(true, true, "no_weak_target", false)]
		[TestCase(true, false, "all_lost", false)]
		public void EarlyEndClosesOnlyTheUnlaunchedBusyWindow(bool busy, bool launched, string reason, bool closes)
		{
			var probe = 100;
			var closed = RaidPickCA.CloseEmptyWindow(busy, launched, reason, 1600, ref probe);
			Assert.That(closed, Is.EqualTo(closes));
			Assert.That(probe, Is.EqualTo(closes ? 1600 : 100));
		}
	}
}
