// M2-c step 1 + step 2 (CONSOLIDATE_FINISH_M2C_GARRISON_LOAD_PROOF_03/04, proof 04 R1 and R3): source pins for the GarrisonDefense seam.
// C-1: the picked unit is claimed BEFORE EnterGarrison is queued, and only a successful claim orders it.
// N1 (step 1): a refused claim does not spend an earmark slot.
// G9 / R3: a ChangeOwnerOnGarrisoner building is never unloaded: the guard is evaluated in Defense before the request, and GarrisonContest's grant refuses it too.
// Step 2 / R1: Defense is a requester for the building lane. GarrisonContest is the one module that queues a building Unload, and only on a grant.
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

		static string Contest() => Source("mods/Cameo/Traits/BotModules/GarrisonContestBotModule.cs");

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
		public void FailedClaimSkipsTheEnterGarrisonOrderAndSpendsNoSlot()
		{
			var text = Defense();
			Assert.That(text, Does.Contain("!leases.TryClaim(pick, LeaseOwner, BotLeasePurpose.Garrison, LeaseHeartbeatTicks()))\n"), "claim is a gate");
			var decrement = text.IndexOf("pendingWeight--; // step 1 N1", StringComparison.Ordinal);
			var skip = text.IndexOf("continue;", decrement < 0 ? 0 : decrement, StringComparison.Ordinal);
			Assert.That(decrement, Is.GreaterThanOrEqualTo(0), "a refused claim gives its earmark slot back (N1)");
			Assert.That(skip, Is.GreaterThan(decrement), "the decrement is directly before the continue");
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
		public void ChangeOwnerOnGarrisonerGuardStaysBeforeTheRequestAndTheFreeSpecialistCheck()
		{
			var text = Defense();
			var guard = text.IndexOf("!garrison.Info.HasTraitInfo<OpenRA.Mods.AS.Traits.ChangeOwnerOnGarrisonerInfo>()", StringComparison.Ordinal);
			var request = text.IndexOf("RequestBuildingUnload(bot, player, garrison);", StringComparison.Ordinal);
			var specialist = text.IndexOf("FindFreeSpecialist(player, leases, wanted) != null", StringComparison.Ordinal);
			Assert.That(guard, Is.GreaterThanOrEqualTo(0), "the CoOG guard exists (R3: kept)");
			Assert.That(request, Is.GreaterThan(guard), "the guard is evaluated before the request");
			Assert.That(specialist, Is.GreaterThan(guard), "the cheap trait test runs before the specialist scan (N2)");
		}

		[Test]
		public void DefenseQueuesNoBuildingUnloadItself()
		{
			Assert.That(Defense().Split(new[] { "new Order(\"Unload\"" }, StringSplitOptions.None).Length - 1, Is.EqualTo(0), "Defense never orders an Unload; it requests one");
		}

		[Test]
		public void GarrisonContestIsTheOnlyBuildingUnloadSite()
		{
			Assert.That(Contest().Split(new[] { "new Order(\"Unload\", building" }, StringSplitOptions.None).Length - 1, Is.EqualTo(1), "one Unload site, on a grant");
		}

		[Test]
		public void TheGrantRefusesMobileCoOGAndEmptyBuildings()
		{
			var text = Contest();
			var method = text.IndexOf("public bool TryGrantBuildingUnload(IBot bot, Actor building)", StringComparison.Ordinal);
			var unload = text.IndexOf("new Order(\"Unload\", building", StringComparison.Ordinal);
			Assert.That(method, Is.GreaterThanOrEqualTo(0), "the grant exists");
			Assert.That(text.IndexOf("HasTraitInfo<MobileInfo>()", method, StringComparison.Ordinal), Is.GreaterThan(method).And.LessThan(unload), "Mobile refused before the order");
			Assert.That(text.IndexOf("HasTraitInfo<GarrisonableInfo>()", method, StringComparison.Ordinal), Is.GreaterThan(method).And.LessThan(unload), "Garrisonable refused before the order");
			var scope = text.IndexOf("BotIssuer.IssueAs(BotIssuer.Of(this, player.PlayerActor))", method, StringComparison.Ordinal);
			Assert.That(scope, Is.GreaterThan(method).And.LessThan(unload), "the grant is charged to GC's own identity, not to the ticking Defense");
			Assert.That(text.IndexOf("HasTraitInfo<OpenRA.Mods.AS.Traits.ChangeOwnerOnGarrisonerInfo>()", method, StringComparison.Ordinal), Is.GreaterThan(method).And.LessThan(unload), "CoOG refused before the order (R3)");
			Assert.That(text.IndexOf("IsEmpty()", method, StringComparison.Ordinal), Is.GreaterThan(method).And.LessThan(unload), "an empty building queues nothing");
		}

		[Test]
		public void DefenseRequestsThroughTheContestTraitOnThePlayerActor()
		{
			Assert.That(Defense(), Does.Contain("player.PlayerActor.TraitOrDefault<GarrisonContestBotModule>()"));
		}

		[Test]
		public void MobileTransportsAreNotDefenseGarrisons()
		{
			Assert.That(Defense(), Does.Contain("!a.Info.HasTraitInfo<MobileInfo>() // R1"), "Mobile decides: a Garrisonable transport is the LoadCargo lane");
		}
	}
}
