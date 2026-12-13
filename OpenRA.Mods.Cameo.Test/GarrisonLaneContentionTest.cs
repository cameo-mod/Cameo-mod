// M2-c step 2 (proof 04 R2): same-unit contention with a LIVE lease registry for the genericbot trio GarrisonContest + GarrisonDefense +
// LoadCargo, and classic LoadGarrisoner alone. The registry is the real BotLeaseTable, keyed by the unit's Actor reference.
// Scope, stated plainly: the order-gate strict switch is not exercised here (no world). The strict on/off axis is modelled by the table's
// generation enforcement, which is what the token-required claims check. Whole-world strict tests are owed with the parting design.
using System;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class GarrisonLaneContentionTest
	{
		const string Contest = nameof(GarrisonContestBotModule);
		const string Defense = nameof(GarrisonDefenseBotModule);
		const string Cargo = nameof(LoadCargoBotModuleAS);
		const string Classic = nameof(LoadGarrisonerBotModuleCA);

		// The live registry: the real table, the same surface the modules call (TryClaim, Release, IsClaimedByOther, LeaseOf).
		sealed class LiveRegistry : IBotUnitLeases
		{
			public readonly BotLeaseTable<Actor> Table;
			public int Tick;

			public LiveRegistry(bool enforceGenerations) { Table = new BotLeaseTable<Actor>(enforceGenerations); }

			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) =>
				Table.TryClaim(actor, owner, purpose, Tick, durationTicks);

			public void Release(Actor actor, string owner) => Table.Release(actor, owner);

			public bool IsClaimedByOther(Actor actor, string owner) => Table.IsClaimedByOther(actor, owner, Tick);

			public BotLease? LeaseOf(Actor actor) => Table.LeaseOf(actor, Tick);

			public bool Preempt(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks)
			{
				Table.Preempt(actor, owner, purpose, Tick, durationTicks);
				return true;
			}

			public bool Transfer(Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks)
			{
				Table.Transfer(actor, newOwner, purpose, Tick, durationTicks);
				return true;
			}
		}

		// A key only: the table never reads an Actor member, so an uninitialised instance is a stable reference identity.
		static Actor Unit() => (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));

		[TestCase(true)]
		[TestCase(false)]
		public void ContestClaimRefusesDefenseAndLoadCargoOnTheSameUnit(bool enforceGenerations)
		{
			var leases = new LiveRegistry(enforceGenerations);
			var unit = Unit();
			Assert.That(leases.TryClaim(unit, Contest, BotLeasePurpose.Garrison, 400), Is.True, "GarrisonContest claims first");
			Assert.That(leases.TryClaim(unit, Defense, BotLeasePurpose.Garrison, 400), Is.False, "Defense is refused on the same unit");
			Assert.That(leases.TryClaim(unit, Cargo, BotLeasePurpose.Mission, 400), Is.False, "LoadCargo is refused on the same unit");
			Assert.That(leases.IsClaimedByOther(unit, Defense), Is.True);
			Assert.That(leases.LeaseOf(unit)?.Owner, Is.EqualTo(Contest), "the holder is still GarrisonContest");
		}

		[TestCase(true)]
		[TestCase(false)]
		public void DefenseClaimIsHeldUntilItIsReleasedThenContestMayClaim(bool enforceGenerations)
		{
			var leases = new LiveRegistry(enforceGenerations);
			var unit = Unit();
			Assert.That(leases.TryClaim(unit, Defense, BotLeasePurpose.Garrison, 400), Is.True);
			Assert.That(leases.TryClaim(unit, Contest, BotLeasePurpose.Garrison, 400), Is.False, "Contest is refused while Defense holds the unit");
			leases.Release(unit, Defense);
			Assert.That(leases.TryClaim(unit, Contest, BotLeasePurpose.Garrison, 400), Is.True, "after the dispatch the unit is free");
		}

		[TestCase(true)]
		[TestCase(false)]
		public void LoadCargoClaimOnATransportRefusesTheGarrisonLanes(bool enforceGenerations)
		{
			var leases = new LiveRegistry(enforceGenerations);
			var transport = Unit();
			Assert.That(leases.TryClaim(transport, Cargo, BotLeasePurpose.Mission, 400), Is.True, "the transport lane is LoadCargo's");
			Assert.That(leases.TryClaim(transport, Contest, BotLeasePurpose.Garrison, 400), Is.False);
			Assert.That(leases.TryClaim(transport, Defense, BotLeasePurpose.Garrison, 400), Is.False);
		}

		[TestCase(true)]
		[TestCase(false)]
		public void AnExpiredClaimIsNoLongerContested(bool enforceGenerations)
		{
			var leases = new LiveRegistry(enforceGenerations) { Tick = 0 };
			var unit = Unit();
			Assert.That(leases.TryClaim(unit, Defense, BotLeasePurpose.Garrison, 10), Is.True);
			leases.Tick = 20;
			Assert.That(leases.TryClaim(unit, Contest, BotLeasePurpose.Garrison, 400), Is.True, "the lease ran out at tick 10");
		}

		[Test]
		public void ClassicLoadGarrisonerHoldsItsUnitAlone()
		{
			var leases = new LiveRegistry(enforceGenerations: false);
			var unit = Unit();
			Assert.That(leases.TryClaim(unit, Classic, BotLeasePurpose.Garrison, 400), Is.True);
			Assert.That(leases.TryClaim(unit, Classic, BotLeasePurpose.Garrison, 400), Is.True, "the holder renews its own claim");
			Assert.That(leases.TryClaim(unit, Contest, BotLeasePurpose.Garrison, 400), Is.False, "a second owner is refused while classic holds the unit");
		}
	}
}
