// M2-c step 1 (CONSOLIDATE_FINISH_M2C_GARRISON_LOAD_PROOF_03/04): source pins for the GarrisonDefense interim fixes.
// C-1: the picked unit is claimed BEFORE EnterGarrison is queued, and only a successful claim orders it.
// G9 (Workhorse W1): a ChangeOwnerOnGarrisoner building is never the subject of a Defense Unload (retired in step 2).
using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class GarrisonDefenseClaimFirstTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Defense() => Source("mods/Cameo/Traits/BotModules/GarrisonDefenseBotModule.cs");

		[Test]
		public void PickedUnitIsClaimedBeforeEnterGarrisonIsQueued()
		{
			var text = Defense();
			var claim = text.IndexOf("TryClaim(pick, LeaseOwner, BotLeasePurpose.Garrison", StringComparison.Ordinal);
			var order = text.IndexOf("new Order(\"EnterGarrison\", pick", StringComparison.Ordinal);
			Assert.That(claim, Is.GreaterThanOrEqualTo(0), "the pick is claimed");
			Assert.That(order, Is.GreaterThanOrEqualTo(0), "the EnterGarrison order exists");
			Assert.That(claim, Is.LessThan(order), "claim before order (C-1)");
		}

		[Test]
		public void FailedClaimSkipsTheEnterGarrisonOrder()
		{
			var text = Defense();
			Assert.That(text, Does.Contain("!leases.TryClaim(pick, LeaseOwner, BotLeasePurpose.Garrison, LeaseHeartbeatTicks()))\n"), "claim is a gate");
			Assert.That(text, Does.Contain("continue;"), "a refused claim queues nothing");
		}

		[Test]
		public void EnterGarrisonIsQueuedOnlyOnce()
		{
			var text = Defense();
			var count = 0;
			var index = 0;
			while ((index = text.IndexOf("new Order(\"EnterGarrison\"", index, StringComparison.Ordinal)) >= 0)
			{
				count++;
				index += 1;
			}

			Assert.That(count, Is.EqualTo(1), "one EnterGarrison order site, guarded by the claim above");
		}

		[Test]
		public void ChangeOwnerOnGarrisonerBuildingIsNeverUnloadedByDefense()
		{
			var text = Defense();
			var guard = text.IndexOf("!garrison.Info.HasTraitInfo<OpenRA.Mods.AS.Traits.ChangeOwnerOnGarrisonerInfo>()", StringComparison.Ordinal);
			var unload = text.IndexOf("new Order(\"Unload\", garrison", StringComparison.Ordinal);
			Assert.That(guard, Is.GreaterThanOrEqualTo(0), "the CoOG guard exists (G9 interim)");
			Assert.That(unload, Is.GreaterThanOrEqualTo(0), "the Unload order exists");
			Assert.That(guard, Is.LessThan(unload), "the guard is evaluated before the Unload is queued");
		}

		[Test]
		public void OnlyOneUnloadSiteExists()
		{
			var text = Defense();
			Assert.That(text.Split(new[] { "new Order(\"Unload\"" }, StringSplitOptions.None).Length - 1, Is.EqualTo(1), "one Unload site, guarded by G9");
		}
	}
}
