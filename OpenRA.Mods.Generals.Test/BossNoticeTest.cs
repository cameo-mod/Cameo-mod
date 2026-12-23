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

using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>Which announcer line and voice GeneralsBossNotice chooses.</summary>
	[TestFixture]
	public sealed class BossNoticeTest
	{
		static BitSet<TargetableType> Types(params string[] t)
		{
			return new BitSet<TargetableType>(t);
		}

		[Test]
		public void ABossOwnerHearsTheBossNotificationWithNoFactionPrefix()
		{
			var (n, v) = GeneralsBossNotice.Choose(true, "OurBuildingCaptured", "GenBossBuildingStolen", "china");
			Assert.That(n, Is.EqualTo("GenBossBuildingStolen"));
			Assert.That(v, Is.EqualTo(GeneralsBossNotice.BossVoice));
		}

		[Test]
		public void AnOrdinaryOwnerHearsTheOrdinaryNotificationWithItsFactionVoice()
		{
			var (n, v) = GeneralsBossNotice.Choose(false, "OurBuildingCaptured", "GenBossBuildingStolen", "china");
			Assert.That(n, Is.EqualTo("OurBuildingCaptured"));
			Assert.That(v, Is.EqualTo("china"));
		}

		[Test]
		public void ABossOwnerWithNoBossNotificationFallsBackToTheOrdinaryOne()
		{
			var (n, v) = GeneralsBossNotice.Choose(true, "BaseAttack", null, "china");
			Assert.That(n, Is.EqualTo("BaseAttack"));
			Assert.That(v, Is.EqualTo("china"));
			(n, v) = GeneralsBossNotice.Choose(true, "BaseAttack", "", "china");
			Assert.That(n, Is.EqualTo("BaseAttack"));
		}

		[Test]
		public void AnEmptyOrdinaryNotificationStaysEmptyForAnOrdinaryOwner()
		{
			var (n, _) = GeneralsBossNotice.Choose(false, null, "GenBossBuildingSabotaged", "gla");
			Assert.That(n, Is.Null);
		}

		[Test]
		public void AnInfiltrationOfAnAcceptedTypeIsAccepted()
		{
			Assert.That(GeneralsBossNotice.Accepts(Types("SpyInfiltrate"), Types("SpyInfiltrate", "ThiefInfiltrate")), Is.True);
			Assert.That(GeneralsBossNotice.Accepts(Types("ThiefInfiltrate"), Types("SpyInfiltrate", "ThiefInfiltrate")), Is.True);
		}

		[Test]
		public void AnInfiltrationOfAnotherTypeIsNotAccepted()
		{
			Assert.That(GeneralsBossNotice.Accepts(Types("Vehicle"), Types("SpyInfiltrate")), Is.False);
			Assert.That(GeneralsBossNotice.Accepts(Types("SpyInfiltrate"), default), Is.False);
		}

		[Test]
		public void TheInfoDefaultsMatchTheStockCaptureNotification()
		{
			var i = new GeneralsBossNoticeInfo();
			Assert.That(i.NewOwnerVoice, Is.True);
			Assert.That(i.LoseNewOwnerVoice, Is.False);
			Assert.That(i.Notification, Is.Null);
			Assert.That(i.BossPrerequisites, Is.EqualTo(new[] { "china_branchpick_boss" }));
		}

		[Test]
		public void TheInfoAcceptsSpyInfiltrationByDefault()
		{
			var i = new GeneralsBossNoticeInfo();
			Assert.That(GeneralsBossNotice.Accepts(Types("SpyInfiltrate"), i.InfiltrationTypes), Is.True);
			Assert.That(GeneralsBossNotice.Accepts(Types("Vehicle"), i.InfiltrationTypes), Is.False);
		}
	}
}
