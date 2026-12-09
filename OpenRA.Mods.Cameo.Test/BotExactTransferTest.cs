#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// CONSOLIDATE-FINISH slice R6, EXACT-TRANSFER (row lease_exact_releases; design CONSOLIDATE_FINISH_01_DESIGN_03 faf5c14b section 2; Sonnet review 985b80ee; Leader ruling
	// 12-09: no hand-back, a refused run frees what it took, as master). The transport commander was the last caller of the unconditional Transfer: it took a passenger
	// from ANY holder. World-free: a fake service over the production lease table, plus a source pin on the one call site (the module needs a world).
	[TestFixture]
	public sealed class BotExactTransferTest
	{
		const string Transport = "FransTransportCommanderBotModule";
		const string Capture = "CaptureManagerBotModuleCA";
		const string Engineer = "EngineerBotModule";
		const string Squad = "SquadManagerBotModuleCA";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string needle) => text.Split(needle).Length - 1;

		sealed class Leases : IBotUnitLeases
		{
			public readonly BotLeaseTable<int> Table = new(true, 0);
			public int Tick { get; set; }
			public bool Exact;
			public int LegacyTransfers;
			public int ExpectedTransfers;

			// Set to simulate a lease that changes between the read and the transfer.
			public Action BeforeExpectedTransfer;

			public bool ExactReleases => Exact;

			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int ticks) => Table.TryClaim(1, owner, purpose, Tick, ticks);
			public BotLease? LeaseOf(Actor actor) => Table.LeaseOf(1, Tick);
			public void Release(Actor actor, string owner) => Table.Release(1, owner);
			public bool Release(Actor actor, string owner, long token) => Table.Release(1, owner, token, Tick);
			public bool IsClaimedByOther(Actor actor, string owner) => Table.IsClaimedByOther(1, owner, Tick);
			public bool Preempt(Actor actor, string owner, BotLeasePurpose purpose, int ticks) { Table.Preempt(1, owner, purpose, Tick, ticks); return true; }

			public bool Transfer(Actor actor, string owner, BotLeasePurpose purpose, int ticks)
			{
				LegacyTransfers++;
				return Table.Transfer(1, owner, purpose, Tick, ticks) > 0;
			}

			public long TransferLease(Actor actor, string expectedOwner, long expectedToken, string newOwner, BotLeasePurpose purpose, int ticks)
			{
				ExpectedTransfers++;
				BeforeExpectedTransfer?.Invoke();
				return Table.Transfer(1, expectedOwner, expectedToken, newOwner, purpose, Tick, ticks);
			}
		}

		static Leases Held(string owner, BotLeasePurpose purpose, bool exact)
		{
			var l = new Leases { Exact = exact };
			Assert.That(l.TryClaim(null, owner, purpose, 500), Is.True);
			return l;
		}

		static bool Take(Leases l) => BotMissionLease.TakeFromCapture(l, null, Transport, BotLeasePurpose.Mission, 300);

		// ---- row on -------------------------------------------------------------------------------------------------------------------------------------

		[Test]
		public void AFreeUnitIsClaimed()
		{
			var l = new Leases { Exact = true };
			Assert.That(Take(l), Is.True);
			Assert.That(l.LeaseOf(null), Is.Not.Null);
			Assert.That(l.LeaseOf(null).Value.Owner, Is.EqualTo(Transport));
			Assert.That(l.LeaseOf(null).Value.Purpose, Is.EqualTo(BotLeasePurpose.Mission));
			Assert.That((l.LegacyTransfers, l.ExpectedTransfers), Is.EqualTo((0, 0)), "a free unit needs no transfer");
		}

		[TestCase(Capture)]
		[TestCase(Engineer)]
		public void AUnitHeldForCaptureIsHandedOverByOwnerAndToken(string holder)
		{
			var l = Held(holder, BotLeasePurpose.Capture, true);
			var before = l.LeaseOf(null).Value.Token;
			Assert.That(Take(l), Is.True);
			var now = l.LeaseOf(null).Value;
			Assert.That(now.Owner, Is.EqualTo(Transport));
			Assert.That(now.Purpose, Is.EqualTo(BotLeasePurpose.Mission));
			Assert.That(now.Token, Is.Not.EqualTo(before), "a handoff is a new lease");
			Assert.That((l.LegacyTransfers, l.ExpectedTransfers), Is.EqualTo((0, 1)), "the guarded transfer, never the unconditional one");
		}

		[TestCase(Squad, BotLeasePurpose.Squad)]
		[TestCase(Squad, BotLeasePurpose.Emergency)]
		[TestCase(Engineer, BotLeasePurpose.Engineer)]
		public void AUnitHeldForAnythingElseIsRefusedAndKeepsItsLease(string holder, BotLeasePurpose purpose)
		{
			var l = Held(holder, purpose, true);
			var before = l.LeaseOf(null).Value;
			Assert.That(Take(l), Is.False);
			Assert.That(l.LeaseOf(null).Value, Is.EqualTo(before), "the holder's lease is untouched");
			Assert.That((l.LegacyTransfers, l.ExpectedTransfers), Is.EqualTo((0, 0)));
		}

		[Test]
		public void ALeaseThatChangedSinceTheReadIsNotOverwritten()
		{
			// The capture manager's lease is read; before the transfer lands the unit is released and the squad manager takes it. The stale token must lose.
			var l = Held(Capture, BotLeasePurpose.Capture, true);
			l.BeforeExpectedTransfer = () =>
			{
				l.Table.Release(1, Capture);
				Assert.That(l.Table.TryClaim(1, Squad, BotLeasePurpose.Squad, l.Tick, 500), Is.True);
			};

			Assert.That(Take(l), Is.False);
			Assert.That(l.LeaseOf(null).Value.Owner, Is.EqualTo(Squad));
		}

		[Test]
		public void AUnitTheTransportAlreadyHoldsIsKept()
		{
			var l = Held(Transport, BotLeasePurpose.Mission, true);
			var before = l.LeaseOf(null).Value.Token;
			Assert.That(Take(l), Is.True);
			Assert.That(l.LeaseOf(null).Value.Token, Is.EqualTo(before), "same owner, same purpose = a renewal");
			Assert.That((l.LegacyTransfers, l.ExpectedTransfers), Is.EqualTo((0, 0)));
		}

		[Test]
		public void ARefusedRunFreesWhatItTook()
		{
			// The caller's rule (no hand-back): the passenger taken from the capture seam is released, and the seam can claim it again at once.
			var l = Held(Capture, BotLeasePurpose.Capture, true);
			Assert.That(Take(l), Is.True);
			BotMissionLease.EndExact(l, null, Transport, BotLeasePurpose.Mission);
			Assert.That(l.LeaseOf(null), Is.Null);
			Assert.That(l.TryClaim(null, Capture, BotLeasePurpose.Capture, 500), Is.True);
		}

		// ---- row off = master ---------------------------------------------------------------------------------------------------------------------------

		[TestCase(Squad, BotLeasePurpose.Squad)]
		[TestCase(Capture, BotLeasePurpose.Capture)]
		public void RowOffTakesFromAnyHolderAsBefore(string holder, BotLeasePurpose purpose)
		{
			var l = Held(holder, purpose, false);
			Assert.That(Take(l), Is.True);
			Assert.That(l.LeaseOf(null).Value.Owner, Is.EqualTo(Transport));
			Assert.That((l.LegacyTransfers, l.ExpectedTransfers), Is.EqualTo((1, 0)));
		}

		[Test]
		public void NoRegistryMeansTaken()
		{
			Assert.That(BotMissionLease.TakeFromCapture(null, null, Transport, BotLeasePurpose.Mission, 300), Is.True);
		}

		// ---- the site -----------------------------------------------------------------------------------------------------------------------------------

		[Test]
		public void TheTransportCommanderTakesPassengersThroughTheSeam()
		{
			var text = Source("mods/Fransbot/Traits/FransTransportCommanderBotModule.cs");
			Assert.That(Count(text, "BotMissionLease.TakeFromCapture(leases, passengers[i], LeaseOwner, BotLeasePurpose.Mission, Info.TransportLeaseTicks)"), Is.EqualTo(1));
			Assert.That(Count(text, "BotUnitLeases.Transfer("), Is.Zero, "the unconditional transfer has no caller left in the module");

			// All-or-nothing, as master: the first refusal frees every passenger already taken in this call.
			var at = text.IndexOf("BotMissionLease.TakeFromCapture(", StringComparison.Ordinal);
			var tail = text.Substring(at, 600);
			Assert.That(tail, Does.Contain("foreach (var taken in legs)\n\t\t\t\t\tBotMissionLease.EndExact(leases, taken.Passenger, LeaseOwner, BotLeasePurpose.Mission);\n\t\t\t\treturn false;"));
		}
	}
}
