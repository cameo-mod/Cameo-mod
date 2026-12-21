#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Test
{
	[TestFixture]
	public sealed class NotifyOwnerWhenSeenTest
	{
		[Test]
		public void OwnerHearsItWhenAnOpponentSeesTheActor()
		{
			Assert.That(NotifyOwnerWhenSeen.ShouldNotifyOwner(true, true, false, true), Is.True);
		}

		[Test]
		public void NobodyHearsItOnAMachineThatRendersAnotherPlayer()
		{
			Assert.That(NotifyOwnerWhenSeen.ShouldNotifyOwner(true, false, false, true), Is.False);
		}

		[Test]
		public void AnAllyWatcherDoesNotTrigger()
		{
			Assert.That(NotifyOwnerWhenSeen.ShouldNotifyOwner(true, true, true, true), Is.False);
		}

		[Test]
		public void TheWatchersRateLimitIsHonoured()
		{
			Assert.That(NotifyOwnerWhenSeen.ShouldNotifyOwner(false, true, false, true), Is.False);
		}

		[Test]
		public void NoNotificationConfiguredMeansSilence()
		{
			Assert.That(NotifyOwnerWhenSeen.ShouldNotifyOwner(true, true, false, false), Is.False);
		}
	}
}
