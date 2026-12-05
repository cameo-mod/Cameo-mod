using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class ExpansionMcvLeaseTest
	{
		// Actor-independent adapter uses the production lease table and order gate. No world/game is created.
		sealed class Leases : IBotUnitLeases
		{
			public readonly BotLeaseTable<int> Table = new();
			public int Tick;
			public int Key = 1;
			public int Transfers;
			public bool Live = true;
			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int ticks) =>
				Live && Table.TryClaim(Key, owner, purpose, Tick, ticks);
			public BotLease? LeaseOf(Actor actor) => Table.LeaseOf(Key, Tick);
			public void Release(Actor actor, string owner) => Table.Release(Key, owner);
			public bool IsClaimedByOther(Actor actor, string owner) => Table.IsClaimedByOther(Key, owner, Tick);
			public bool Preempt(Actor actor, string owner, BotLeasePurpose purpose, int ticks)
			{
				if (!Live)
					return false;
				Table.Preempt(Key, owner, purpose, Tick, ticks);
				return true;
			}
			public bool Transfer(Actor actor, string owner, BotLeasePurpose purpose, int ticks)
			{
				if (!Live)
					return false;
				Transfers++;
				Table.Transfer(Key, owner, purpose, Tick, ticks);
				return true;
			}

			// The token-required members the production registry implements (UBA-CORE-01b).
			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int ticks, out long token)
			{
				token = 0;
				return Live && Table.TryClaim(Key, owner, purpose, Tick, ticks, out token);
			}

			public bool Release(Actor actor, string owner, long token) => Table.Release(Key, owner, token, Tick);

			public long TransferLease(Actor actor, string expectedOwner, long expectedToken, string newOwner, BotLeasePurpose purpose, int ticks)
			{
				if (!Live)
					return 0;
				var token = Table.Transfer(Key, expectedOwner, expectedToken, newOwner, purpose, Tick, ticks);
				if (token != 0)
					Transfers++;
				return token;
			}
		}

		[TestCase(false)]
		[TestCase(true)]
		public void PrebuildAcquisitionAndHeartbeatPermitEveryExpansionOrder(bool oldDemandLease)
		{
			var leases = new Leases();
			if (oldDemandLease)
				leases.TryClaim(null, nameof(BaseBuilderBotModuleCA), BotLeasePurpose.McvExpansion, 100);
			var gate = new BotOrderGate<int>();
			long token = 0;
			for (var i = 0; i < 75; i++)
			{
				leases.Tick = i * 25;
				Assert.That(ExpansionMcvLease.Acquire(leases, null, 100, out token), Is.True);
				// Both Move and queued DeployTransform traverse the same ownership verdict.
				for (var order = 0; order < 2; order++)
					Assert.That(gate.Judge("McvExpansionManagerBotModule@0", leases.LeaseOf(null)?.Owner,
						true, false, null).Verdict, Is.EqualTo(BotOrderVerdict.Allow));
			}
			Assert.That(gate.Refused, Is.Zero);
			Assert.That(leases.Transfers, Is.EqualTo(oldDemandLease ? 1 : 0));
			ExpansionMcvLease.Release(leases, null, token);
			Assert.That(leases.LeaseOf(null), Is.Null);
		}

		[Test]
		public void OldBaseBuilderOwnerReproducesTheRefusal()
		{
			var leases = new Leases();
			leases.TryClaim(null, nameof(BaseBuilderBotModuleCA), BotLeasePurpose.McvExpansion, 100);
			Assert.That(BotOrderGate<int>.Decide("McvExpansionManagerBotModule@0", leases.LeaseOf(null)?.Owner,
				true, false, null), Is.EqualTo(BotOrderVerdict.Refuse));
		}

		[TestCase("SquadManagerBotModuleCA", BotLeasePurpose.Emergency)]
		[TestCase("ScoutBotModule", BotLeasePurpose.McvExpansion)]
		[TestCase("BaseBuilderBotModuleCA", BotLeasePurpose.Emergency)]
		[TestCase("McvExpansionManagerBotModule", BotLeasePurpose.Emergency)]
		public void UnrelatedOrEmergencyLeaseCannotBeTransferredRenewedOrReleased(string owner, BotLeasePurpose purpose)
		{
			var leases = new Leases();
			leases.TryClaim(null, owner, purpose, 500);
			var before = leases.LeaseOf(null);
			Assert.That(ExpansionMcvLease.Acquire(leases, null, 100), Is.False);
			ExpansionMcvLease.Release(leases, null, before.Value.Token);
			Assert.That(leases.LeaseOf(null), Is.EqualTo(before), "an unrelated or emergency lease is never released, even by its own token");
			Assert.That(leases.Transfers, Is.Zero);
		}

		[Test]
		public void RelocationReleasesOldActorAndAcquiresReplacementForIssuer()
		{
			var leases = new Leases();
			Assert.That(ExpansionMcvLease.Acquire(leases, null, 100, out var token), Is.True);
			ExpansionMcvLease.Release(leases, null, token);
			leases.Key = 2;
			Assert.That(ExpansionMcvLease.Acquire(leases, null, 100), Is.True);
			Assert.That(leases.Table.LeaseOf(1, 0), Is.Null);
			Assert.That(leases.LeaseOf(null)?.Owner, Is.EqualTo(ExpansionMcvLease.IssuerOwner));
		}

		[Test]
		public void DeadTravellerCannotAcquireOrTransfer()
		{
			var leases = new Leases();
			leases.TryClaim(null, nameof(BaseBuilderBotModuleCA), BotLeasePurpose.McvExpansion, 100);
			leases.Live = false;
			Assert.That(ExpansionMcvLease.Acquire(leases, null, 100), Is.False);
			Assert.That(leases.Transfers, Is.Zero);
		}

		[Test]
		public void MissingRegistryPreservesUnleasedBehavior()
		{
			Assert.That(ExpansionMcvLease.Acquire(null, null, 100), Is.True);
			Assert.DoesNotThrow(() => ExpansionMcvLease.Release(null, null, 0));
		}
	}
}
