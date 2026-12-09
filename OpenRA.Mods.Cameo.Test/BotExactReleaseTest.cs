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
	// CONSOLIDATE-FINISH slice R1 (row lease_exact_releases; design CONSOLIDATE_FINISH_01_DESIGN_02 525eef96): the two exact release callers
	// (BotMissionLease.EndExact / EndHeld), the miss counter and the switch. World-free: a fake service over the production lease table. No module calls them yet (R2-R5).
	[TestFixture]
	public sealed class BotExactReleaseTest
	{
		const string Eng = "EngineerBotModule";
		const string Crate = "CratePickupBotModule";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		sealed class Leases : IBotUnitLeases
		{
			public readonly BotLeaseTable<int> Table;
			public int Tick;
			public bool Exact;
			public bool Mission;
			public int LegacyReleases;
			public int TokenReleases;
			public int Misses;

			public Leases(long startToken = 0) { Table = new BotLeaseTable<int>(true, startToken); }

			public bool ExactReleases => Exact;
			public bool MissionCallers => Mission;

			public void NoteExactReleaseMiss(Actor actor, string owner, BotLeasePurpose asked, BotLeasePurpose held) => Misses++;

			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int ticks) => Table.TryClaim(1, owner, purpose, Tick, ticks);
			public BotLease? LeaseOf(Actor actor) => Table.LeaseOf(1, Tick);

			public void Release(Actor actor, string owner)
			{
				LegacyReleases++;
				Table.Release(1, owner);
			}

			public bool Release(Actor actor, string owner, long token)
			{
				TokenReleases++;
				return Table.Release(1, owner, token, Tick);
			}

			public bool IsClaimedByOther(Actor actor, string owner) => Table.IsClaimedByOther(1, owner, Tick);
			public bool Preempt(Actor actor, string owner, BotLeasePurpose purpose, int ticks) { Table.Preempt(1, owner, purpose, Tick, ticks); return true; }
			public bool Transfer(Actor actor, string owner, BotLeasePurpose purpose, int ticks) { Table.Transfer(1, owner, purpose, Tick, ticks); return true; }
		}

		// ---- row off: the legacy release, in every case ------------------------------------------------------------------------------------------------

		[Test]
		public void WithTheRowOffBothCallsAreTheLegacyRelease()
		{
			foreach (var held in new[] { false, true })
			{
				var a = new Leases();
				var b = new Leases();
				if (held)
				{
					a.TryClaim(null, Eng, BotLeasePurpose.Engineer, 100);
					b.TryClaim(null, Eng, BotLeasePurpose.Engineer, 100);
				}

				// The purpose named does not matter with the row off: the owner's lease goes, whatever it is for (the old behaviour).
				BotMissionLease.EndExact(a, null, Eng, BotLeasePurpose.Capture);
				BotMissionLease.EndHeld(b, null, Eng);

				foreach (var l in new[] { a, b })
				{
					Assert.That((l.LegacyReleases, l.TokenReleases, l.Misses), Is.EqualTo((1, 0, 0)));
					Assert.That(l.LeaseOf(null), Is.Null);
				}
			}
		}

		[Test]
		public void ANullServiceIsANoOp()
		{
			Assert.DoesNotThrow(() => BotMissionLease.EndExact(null, null, Eng, BotLeasePurpose.Capture));
			Assert.DoesNotThrow(() => BotMissionLease.EndHeld(null, null, Eng));
		}

		// ---- row on: EndExact --------------------------------------------------------------------------------------------------------------------------

		[Test]
		public void EndExactRemovesTheLeaseHeldForThatPurposeByItsToken()
		{
			var l = new Leases { Exact = true };
			l.TryClaim(null, Crate, BotLeasePurpose.Crate, 100);

			BotMissionLease.EndExact(l, null, Crate, BotLeasePurpose.Crate);

			Assert.That(l.LeaseOf(null), Is.Null);
			Assert.That((l.LegacyReleases, l.TokenReleases, l.Misses), Is.EqualTo((0, 1, 0)), "by token, never the legacy path");
		}

		[Test]
		public void EndExactKeepsALeaseHeldForAnotherPurposeAndCountsAMiss()
		{
			// The S13 case: the owner's old job ended late, after the same owner took the unit for a new job (a new purpose = a new lease, a new token).
			var l = new Leases { Exact = true };
			l.TryClaim(null, Eng, BotLeasePurpose.Capture, 100);
			l.Tick = 10;
			l.TryClaim(null, Eng, BotLeasePurpose.Engineer, 100);
			var current = l.LeaseOf(null).Value;

			BotMissionLease.EndExact(l, null, Eng, BotLeasePurpose.Capture);

			Assert.That(l.LeaseOf(null), Is.EqualTo(current), "the new lease survives the late release");
			Assert.That((l.LegacyReleases, l.TokenReleases, l.Misses), Is.EqualTo((0, 0, 1)));

			// Row off, same story: the legacy release destroys the new lease. This is what the row removes.
			var legacy = new Leases();
			legacy.TryClaim(null, Eng, BotLeasePurpose.Capture, 100);
			legacy.TryClaim(null, Eng, BotLeasePurpose.Engineer, 100);
			BotMissionLease.EndExact(legacy, null, Eng, BotLeasePurpose.Capture);
			Assert.That(legacy.LeaseOf(null), Is.Null);
		}

		// ---- the known limit (Code Monkey review 83c56eca, finding 1): pinned so the claim is never widened again without code behind it -----------------

		[Test]
		public void ASamePurposeReJobIsOneLeaseSoALateEndExactEndsIt()
		{
			// The owner's first crate job ends late, after the same owner sent the unit to a second crate. The second claim is a renewal: same lease, same token.
			var l = new Leases { Exact = true };
			l.TryClaim(null, Crate, BotLeasePurpose.Crate, 100);
			var first = l.LeaseOf(null).Value;
			l.Tick = 10;
			l.TryClaim(null, Crate, BotLeasePurpose.Crate, 100);
			Assert.That(l.LeaseOf(null).Value.Token, Is.EqualTo(first.Token), "a same-purpose re-claim keeps the token: the table sees one lease");

			BotMissionLease.EndExact(l, null, Crate, BotLeasePurpose.Crate);

			Assert.That(l.LeaseOf(null), Is.Null, "known limit: the late release ends the second job's lease (as the legacy Release did)");
			Assert.That((l.LegacyReleases, l.TokenReleases, l.Misses), Is.EqualTo((0, 1, 0)), "and it is not a miss");
		}

		[Test]
		public void EndHeldGivesNoLateReleaseProtection()
		{
			// EndHeld names no purpose: after a re-job, for the same or for another purpose, it ends whatever the owner holds now.
			foreach (var second in new[] { BotLeasePurpose.Capture, BotLeasePurpose.Engineer })
			{
				var l = new Leases { Exact = true };
				l.TryClaim(null, Eng, BotLeasePurpose.Capture, 100);
				l.Tick = 10;
				l.TryClaim(null, Eng, second, 100);

				BotMissionLease.EndHeld(l, null, Eng);

				Assert.That(l.LeaseOf(null), Is.Null, second.ToString());
				Assert.That((l.LegacyReleases, l.TokenReleases, l.Misses), Is.EqualTo((0, 1, 0)), second.ToString());
			}
		}

		[Test]
		public void AnotherOwnersLeaseIsNeverEnded()
		{
			// Row on or off, neither call ever ends another owner's lease (Code Monkey review 21bfc5fb: "never weaker than legacy" was the wrong way to say it).
			foreach (var exact in new[] { false, true })
			{
				var l = new Leases { Exact = exact };
				l.TryClaim(null, Crate, BotLeasePurpose.Crate, 100);
				BotMissionLease.EndExact(l, null, Eng, BotLeasePurpose.Capture);
				BotMissionLease.EndHeld(l, null, Eng);
				Assert.That(l.LeaseOf(null)?.Owner, Is.EqualTo(Crate), "exact=" + exact);
			}
		}

		[Test]
		public void ThePurposeCheckHoldsWithTheTokenRowOff()
		{
			// Code Monkey finding 2: with lease_generation_tokens off the table ignores the token of a release. The seam always passes the stored token, so nothing
			// changes: the same purpose is released, another purpose is kept and counted. No runtime gate on the token row is needed.
			var l = new Leases { Exact = true };
			l.Table.EnforceGenerations = false;
			l.TryClaim(null, Eng, BotLeasePurpose.Capture, 100);
			l.Tick = 10;
			l.TryClaim(null, Eng, BotLeasePurpose.Engineer, 100);

			BotMissionLease.EndExact(l, null, Eng, BotLeasePurpose.Capture);
			Assert.That(l.LeaseOf(null)?.Purpose, Is.EqualTo(BotLeasePurpose.Engineer), "another purpose is kept with tokens off too");
			Assert.That(l.Misses, Is.EqualTo(1));

			BotMissionLease.EndExact(l, null, Eng, BotLeasePurpose.Engineer);
			Assert.That(l.LeaseOf(null), Is.Null, "the named purpose is released with tokens off too");
		}

		[Test]
		public void TheDescriptionsStateTheLimit()
		{
			var registry = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			Assert.That(registry, Does.Contain("Limit: a re-claim for the SAME purpose"));
			Assert.That(registry, Does.Not.Contain("took for a new job"), "the withdrawn claim");
			Assert.That(registry, Does.Not.Contain("never weaker"), "the second withdrawn wording");
			Assert.That(registry, Does.Contain("Neither call ever ends another owner's lease"));
			var seam = Source("mods/CA/Traits/BotModules/BotMissionLease.cs");
			Assert.That(seam, Does.Contain("It gives NO late-release protection"));
			Assert.That(seam, Does.Contain("LIMIT (Code Monkey review 83c56eca, finding 1)"));
		}

		[Test]
		public void EndExactLeavesAnotherOwnersLeaseAloneWithoutAMiss()
		{
			var l = new Leases { Exact = true };
			l.TryClaim(null, Crate, BotLeasePurpose.Crate, 100);

			BotMissionLease.EndExact(l, null, Eng, BotLeasePurpose.Crate);
			BotMissionLease.EndHeld(l, null, Eng);

			Assert.That(l.LeaseOf(null)?.Owner, Is.EqualTo(Crate));
			Assert.That((l.LegacyReleases, l.TokenReleases, l.Misses), Is.EqualTo((0, 0, 0)));
		}

		[Test]
		public void AFreeOrExpiredUnitNeedsNothingAndIsNotAMiss()
		{
			var l = new Leases { Exact = true };
			BotMissionLease.EndExact(l, null, Crate, BotLeasePurpose.Crate);
			BotMissionLease.EndHeld(l, null, Crate);

			l.TryClaim(null, Crate, BotLeasePurpose.Crate, 50);
			l.Tick = 50;
			BotMissionLease.EndExact(l, null, Crate, BotLeasePurpose.Capture);
			BotMissionLease.EndHeld(l, null, Crate);

			Assert.That((l.LegacyReleases, l.TokenReleases, l.Misses), Is.EqualTo((0, 0, 0)), "an expired lease is left to the prune");
			Assert.That(l.Table.Count, Is.EqualTo(1));
		}

		[Test]
		public void ARepeatedEndExactIsANoOp()
		{
			var l = new Leases { Exact = true };
			l.TryClaim(null, Crate, BotLeasePurpose.Crate, 100);
			BotMissionLease.EndExact(l, null, Crate, BotLeasePurpose.Crate);
			BotMissionLease.EndExact(l, null, Crate, BotLeasePurpose.Crate);

			Assert.That((l.LegacyReleases, l.TokenReleases, l.Misses), Is.EqualTo((0, 1, 0)));
		}

		// ---- row on: EndHeld ---------------------------------------------------------------------------------------------------------------------------

		[Test]
		public void EndHeldRemovesTheOwnersLeaseWhateverItsPurpose()
		{
			foreach (var purpose in new[] { BotLeasePurpose.Capture, BotLeasePurpose.Engineer })
			{
				var l = new Leases { Exact = true };
				l.TryClaim(null, Eng, purpose, 100);

				BotMissionLease.EndHeld(l, null, Eng);

				Assert.That(l.LeaseOf(null), Is.Null);
				Assert.That((l.LegacyReleases, l.TokenReleases, l.Misses), Is.EqualTo((0, 1, 0)));
			}
		}

		// ---- the token counter at its end, and the other row -------------------------------------------------------------------------------------------

		[Test]
		public void TheLastTokenIsReleasedAndAnExhaustedCounterLeavesNothingToRelease()
		{
			var l = new Leases(long.MaxValue - 1) { Exact = true };
			Assert.That(l.TryClaim(null, Crate, BotLeasePurpose.Crate, 100), Is.True, "the last token");
			BotMissionLease.EndExact(l, null, Crate, BotLeasePurpose.Crate);
			Assert.That(l.LeaseOf(null), Is.Null);

			Assert.That(l.Table.TokensExhausted, Is.True);
			Assert.That(l.TryClaim(null, Crate, BotLeasePurpose.Crate, 100), Is.False, "exhausted: no new lease (fail closed), so no lease without a token exists");
			BotMissionLease.EndExact(l, null, Crate, BotLeasePurpose.Crate);
			BotMissionLease.EndHeld(l, null, Crate);
			Assert.That((l.LegacyReleases, l.TokenReleases, l.Misses), Is.EqualTo((0, 1, 0)), "no fallback to the legacy release, no miss");
		}

		[Test]
		public void TheTwoRowsAreReadIndependently()
		{
			// lease_exact_releases on, lease_mission_callers off: EndExact is exact, End is legacy (a mixed state the registry's needs entry keeps out of a test run).
			var l = new Leases { Exact = true, Mission = false };
			l.TryClaim(null, Crate, BotLeasePurpose.Crate, 100);
			BotMissionLease.EndExact(l, null, Crate, BotLeasePurpose.Crate);
			Assert.That((l.LegacyReleases, l.TokenReleases), Is.EqualTo((0, 1)));

			// lease_mission_callers on, lease_exact_releases off: End is exact, EndExact is legacy (master before R2-R5 with the new row ablated).
			var m = new Leases { Exact = false, Mission = true };
			m.TryClaim(null, Crate, BotLeasePurpose.Crate, 100);
			BotMissionLease.EndExact(m, null, Crate, BotLeasePurpose.Crate);
			Assert.That((m.LegacyReleases, m.TokenReleases), Is.EqualTo((1, 0)));

			var seam = Source("mods/CA/Traits/BotModules/BotMissionLease.cs");
			var exact = seam[seam.IndexOf("public static void EndExact(", StringComparison.Ordinal)..seam.IndexOf("static BotLease? Held(", StringComparison.Ordinal)];
			Assert.That(exact, Does.Not.Contain("leases.MissionCallers"), "EndExact and EndHeld never read the other row");
			var end = seam[seam.IndexOf("public static void End(", StringComparison.Ordinal)..seam.IndexOf("public static void EndExact(", StringComparison.Ordinal)];
			Assert.That(end, Does.Not.Contain("leases.ExactReleases"), "End is untouched: its six callers stay under lease_mission_callers");
		}

		[Test]
		public void AnImplementerWithoutTheRowStaysOnTheLegacyRelease()
		{
			IBotUnitLeases plain = new NoRow();
			Assert.That(plain.ExactReleases, Is.False);
			BotMissionLease.EndExact(plain, null, Eng, BotLeasePurpose.Capture);
			BotMissionLease.EndHeld(plain, null, Eng);
			Assert.That(((NoRow)plain).Releases, Is.EqualTo(2));
			Assert.DoesNotThrow(() => plain.NoteExactReleaseMiss(null, Eng, BotLeasePurpose.Capture, BotLeasePurpose.Engineer), "the default does nothing");
		}

		sealed class NoRow : IBotUnitLeases
		{
			public int Releases;
			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) => true;
			public void Release(Actor actor, string owner) { Releases++; }
			public bool IsClaimedByOther(Actor actor, string owner) => false;
			public BotLease? LeaseOf(Actor actor) => new BotLease(Eng, BotLeasePurpose.Engineer, 0, 100, 7);
			public bool Preempt(Actor actor, string owner, BotLeasePurpose purpose, int durationTicks) => true;
			public bool Transfer(Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks) => true;
		}

		// ---- the switch --------------------------------------------------------------------------------------------------------------------------------

		[Test]
		public void TheRowIsOffInCodeArmedOnceInTheRegistryBlockAndHasAnAblationId()
		{
			var registry = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			Assert.That(registry, Does.Contain("public readonly bool ExactReleases = false;"));
			Assert.That(registry, Does.Contain("exactOn = Info.ExactReleases && !ablateExactReleases.Off(player, AblationIds.LeaseExactReleases);"));
			Assert.That(registry, Does.Contain("public int ExactReleaseMisses { get; private set; }"));
			Assert.That(AblationIds.LeaseExactReleases, Is.EqualTo("lease_exact_releases"));

			var yaml = Source("packaging/ai.yaml");
			var block = yaml[yaml.IndexOf("\tBotUnitLeaseRegistry:\n", StringComparison.Ordinal)..];
			block = block[..block.IndexOf("\t\tRequiresCondition: genericbot\n", StringComparison.Ordinal)];
			Assert.That(block, Does.Contain("\t\tExactReleases: true\n").And.Contain("\t\tMissionCallers: true\n").And.Contain("\t\tLeaseGenerationTokens: true\n"));
			Assert.That(yaml.Split("ExactReleases: true").Length - 1, Is.EqualTo(1), "armed once");
		}

		[Test]
		public void BothLeaseRowsAreInTheIncrementRegistryAndTheNewOneNeedsTheOld()
		{
			var spec = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(spec, Does.Contain("\n  lease_exact_releases: [lease_mission_callers]"), "needs: never applied without the squad's other release path");
			Assert.That(spec, Does.Contain("\n  lease_mission_callers: neutral").And.Contain("\n  lease_exact_releases: neutral"));
			Assert.That(spec, Does.Contain("    BotUnitLeaseRegistry:\n      MissionCallers: true\n"));
			Assert.That(spec, Does.Contain("    BotUnitLeaseRegistry:\n      ExactReleases: true\n"));
		}
	}
}
