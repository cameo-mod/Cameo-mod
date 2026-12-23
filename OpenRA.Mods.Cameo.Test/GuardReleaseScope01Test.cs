#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class GuardReleaseScope01Test
	{
		[Test]
		public void OnlyFreshPredictionsForTheGuardedAssetPassTheAdmissionBars()
		{
			var asset = new CPos(12, 9);
			var eligible = new BotPredictedThreat(asset, 1500, 1500, 1000);
			Assert.That(SquadManagerBotModuleCA.GuardReleaseThreatMatches(eligible, asset, 1500, 1500, 1250, 250), Is.True);
			Assert.That(SquadManagerBotModuleCA.GuardReleaseThreatMatches(eligible, asset, 1500, 1500, 1251, 250), Is.False);
			Assert.That(SquadManagerBotModuleCA.GuardReleaseThreatMatches(eligible with { Target = new CPos(13, 9) }, asset, 1500, 1500, 1001, 250), Is.False);
			Assert.That(SquadManagerBotModuleCA.GuardReleaseThreatMatches(eligible with { EtaTicks = 1501 }, asset, 1500, 1500, 1001, 250), Is.False);
			Assert.That(SquadManagerBotModuleCA.GuardReleaseThreatMatches(eligible with { Value = 1499 }, asset, 1500, 1500, 1001, 250), Is.False);
		}

		[Test]
		public void KnownEscortMayMoveItsRallyAndAnUnrelatedRequestCannotRenewIt()
		{
			var asset = new CPos(12, 9);
			var request = new BotProtectionRequest(asset, 1500, 1200, new BotClaimEpisode("seat_3", "escort", 0, 1));
			Assert.That(SquadManagerBotModuleCA.GuardReleaseRequestMatches(asset, request, request with { Location = new CPos(13, 9) }), Is.True);
			Assert.That(SquadManagerBotModuleCA.GuardReleaseRequestMatches(asset, request, request with { Episode = request.Episode with { Sequence = 2 } }), Is.False);
			Assert.That(SquadManagerBotModuleCA.GuardReleaseRequestMatches(asset, null, request), Is.True);
			Assert.That(SquadManagerBotModuleCA.GuardReleaseRequestMatches(asset, null, request with { Location = new CPos(13, 9) }), Is.False);
		}
	}
}
