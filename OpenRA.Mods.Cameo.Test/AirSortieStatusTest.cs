#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class AirSortieStatusTest
	{
		[TestCase(0, 0, "observed")]
		[TestCase(8, 12, "observed")]
		[TestCase(-1, 0, "not_observed")]
		[TestCase(-1, 1, "not_observed")]
		[TestCase(-1, 2, "unknown")]
		public void MissedObservationRespectsVisitCoverage(int tick, int gap, string status)
		{
			Assert.That(AirSortieEvidence.Status(tick, gap), Is.EqualTo(status));
		}
	}
}
#endif
