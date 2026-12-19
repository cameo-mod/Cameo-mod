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
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class InfiltrationMissionTest
	{
		const string Engineer = nameof(EngineerBotModule);

		[Test]
		public void BothSwitchesAreDormant()
		{
			var info = new EngineerBotModuleInfo();
			Assert.That(info.SharedMissionCore, Is.False);
			Assert.That(info.SpyPolicy, Is.False);
		}

		[Test]
		public void CompetingSquadAndStaleMissionCannotIssue()
		{
			var leases = new BotLeaseTable<int>(true);
			Assert.That(leases.TryClaim(7, "squad", BotLeasePurpose.Squad, 1, 10, out var squad), Is.True);
			Assert.That(leases.TryClaim(7, Engineer, BotLeasePurpose.Mission, 2, 10), Is.False);
			Assert.That(leases.Release(7, "squad", squad, 3), Is.True);
			Assert.That(leases.TryClaim(7, Engineer, BotLeasePurpose.Mission, 4, 10, out var token), Is.True);
			var live = leases.LeaseOf(7, 4);
			var stamp = live.Value.Revision;
			Assert.That(InfiltrationRules.Held(live, Engineer, token, stamp, 4), Is.True);
			Assert.That(InfiltrationRules.Held(live, Engineer, token, stamp, 14), Is.False);
			Assert.That(leases.BeginMission(7, Engineer, token, 5, 10, out var next), Is.True);
			Assert.That(InfiltrationRules.Held(leases.LeaseOf(7, 5), Engineer, token, stamp, 5), Is.False);
			Assert.That(leases.Release(7, Engineer, token, 6), Is.True);
			Assert.That(InfiltrationRules.Held(leases.LeaseOf(7, 6), Engineer, token, next, 6), Is.False);
		}

		[Test]
		public void WaitDoublesWithoutOverflowAndNeverExceedsTheLease()
		{
			Assert.That(InfiltrationRules.Wait(0, 20, 200, 80), Is.EqualTo(20));
			Assert.That(InfiltrationRules.Wait(20, 20, 200, 80), Is.EqualTo(40));
			Assert.That(InfiltrationRules.Wait(int.MaxValue, 20, 200, 80), Is.EqualTo(80));
			Assert.That(InfiltrationRules.Wait(80, 20, 100, 200), Is.EqualTo(100));
		}

		[Test]
		public void LostVisibilityOrDisguiseCancelsTheApproach()
		{
			Assert.That(InfiltrationRules.NeedsAbort(true, false, true, true), Is.True);
			Assert.That(InfiltrationRules.NeedsAbort(false, false, false, true), Is.True);
			Assert.That(InfiltrationRules.NeedsAbort(false, false, true, false), Is.True);
			Assert.That(InfiltrationRules.NeedsAbort(false, false, true, true), Is.False);
		}

		[Test]
		public void UnknownPayoffNeverWinsAndTiesNeedNoDraw()
		{
			Assert.That(InfiltrationRules.Better(0, 1, 1, 0, 2, 2), Is.False);
			Assert.That(InfiltrationRules.Better(9, 2, 4, 9, 3, 1), Is.True);
			Assert.That(InfiltrationRules.Better(9, 2, 3, 9, 2, 4), Is.True);
			Assert.That(InfiltrationRules.Better(9, 2, 4, 9, 2, 3), Is.False);
		}
	}
}
