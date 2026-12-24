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
	// CONSOLIDATE-FINISH slice S1, SQUAD-END-HELD (row lease_exact_releases; design CONSOLIDATE_FINISH_01_DESIGN_03 faf5c14b + DELTA_02 fc16ddd1; Sonnet review 13b7abc4).
	// The squad manager is also the emergency module: a unit the order gate took over is held under its name for Emergency until a heartbeat makes that a Squad lease.
	// A release for the Squad purpose alone left that lease standing for up to EmergencyLeaseTicks. World-free: a fake service over the production lease table, plus source
	// pins on the five sites (the squad manager needs a world, so the site shape is pinned and the rule it calls is tested here).
	[TestFixture]
	public sealed class BotSquadEndHeldTest03
	{
		// GATE-FIX e738fb65 successor: source shape changed in reviewed commit aad4ed0e0; pinned original remains unedited.
		const string Squad = "SquadManagerBotModuleCA";
		const string Other = "EngineerBotModule";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string needle) => text.Split(needle).Length - 1;

		sealed class Leases : IBotUnitLeases
		{
			public readonly BotLeaseTable<int> Table = new(true, 0);
			public int Tick { get; set; }
			public bool Exact;
			public bool Mission;
			public int LegacyReleases;
			public int TokenReleases;
			public int Misses;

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

		static Leases Held(string owner, BotLeasePurpose purpose, bool exact, bool mission)
		{
			var l = new Leases { Exact = exact, Mission = mission };
			Assert.That(l.TryClaim(null, owner, purpose, 500), Is.True);
			return l;
		}

		// ---- the fault and the fix ---------------------------------------------------------------------------------------------------------------------

		[Test]
		public void TheOldCallLeavesAnEmergencyLeaseStanding()
		{
			// Master, both rows on: End(Squad) finds another purpose and does nothing. The unit stays leased to a squad manager that gave it up.
			var l = Held(Squad, BotLeasePurpose.Emergency, exact: true, mission: true);

			BotMissionLease.End(l, null, Squad, BotLeasePurpose.Squad);

			Assert.That(l.LeaseOf(null)?.Purpose, Is.EqualTo(BotLeasePurpose.Emergency));
			Assert.That((l.LegacyReleases, l.TokenReleases), Is.EqualTo((0, 0)));
		}

		[TestCase(BotLeasePurpose.Emergency)]
		[TestCase(BotLeasePurpose.Squad)]
		public void WithTheRowOnEndOwnedEndsWhatTheSquadManagerHolds(BotLeasePurpose held)
		{
			foreach (var mission in new[] { false, true })
			{
				var l = Held(Squad, held, exact: true, mission);

				BotMissionLease.EndOwned(l, null, Squad, BotLeasePurpose.Squad);

				Assert.That(l.LeaseOf(null), Is.Null, $"{held} mission {mission}");
				Assert.That((l.LegacyReleases, l.TokenReleases, l.Misses), Is.EqualTo((0, 1, 0)), "by token, and never a miss");
			}
		}

		[Test]
		public void AnotherOwnersLeaseIsNeverEnded()
		{
			foreach (var exact in new[] { false, true })
				foreach (var mission in new[] { false, true })
				{
					var l = Held(Other, BotLeasePurpose.Capture, exact, mission);

					BotMissionLease.EndOwned(l, null, Squad, BotLeasePurpose.Squad);

					Assert.That(l.LeaseOf(null)?.Owner, Is.EqualTo(Other), $"exact {exact} mission {mission}");
				}
		}

		[Test]
		public void AUnitWithNoLeaseNeedsNothing()
		{
			var l = new Leases { Exact = true, Mission = true };

			BotMissionLease.EndOwned(l, null, Squad, BotLeasePurpose.Squad);

			Assert.That((l.LegacyReleases, l.TokenReleases, l.Misses), Is.EqualTo((0, 0, 0)));
		}

		// ---- row off = master: EndOwned is End for the Squad purpose, whatever the mission-callers row says --------------------------------------------

		[TestCase(BotLeasePurpose.Emergency)]
		[TestCase(BotLeasePurpose.Squad)]
		public void WithTheRowOffEndOwnedIsTheOldCall(BotLeasePurpose held)
		{
			foreach (var mission in new[] { false, true })
			{
				// A service is present in both arms (a null service returns at once and would prove nothing).
				var a = Held(Squad, held, exact: false, mission);
				var b = Held(Squad, held, exact: false, mission);

				BotMissionLease.EndOwned(a, null, Squad, BotLeasePurpose.Squad);
				BotMissionLease.End(b, null, Squad, BotLeasePurpose.Squad);

				Assert.That(a.LeaseOf(null)?.Purpose, Is.EqualTo(b.LeaseOf(null)?.Purpose), $"{held} mission {mission}");
				Assert.That((a.LegacyReleases, a.TokenReleases, a.Misses), Is.EqualTo((b.LegacyReleases, b.TokenReleases, b.Misses)), $"{held} mission {mission}");
			}

			// The case the row changes: mission callers on, an Emergency lease. Row off keeps it (master).
			var kept = Held(Squad, BotLeasePurpose.Emergency, exact: false, mission: true);
			BotMissionLease.EndOwned(kept, null, Squad, BotLeasePurpose.Squad);
			Assert.That(kept.LeaseOf(null)?.Purpose, Is.EqualTo(BotLeasePurpose.Emergency));
		}

		// ---- the gate in front of three sites (Sonnet condition 1) -------------------------------------------------------------------------------------

		[Test]
		public void AUnitTheClaimedSetDoesNotNameIsReleasedOnlyWithTheRowOn()
		{
			Assert.That(BotMissionLease.ReleasesUnlisted(null), Is.False, "no service = the old gate");
			Assert.That(BotMissionLease.ReleasesUnlisted(new Leases { Exact = false, Mission = true }), Is.False, "row off = the old gate (master)");
			Assert.That(BotMissionLease.ReleasesUnlisted(new Leases { Exact = true }), Is.True);

			// The site rule, as written at the three gated sites: (inClaimedSet | ReleasesUnlisted) decides whether EndOwned runs.
			foreach (var exact in new[] { false, true })
			{
				var l = Held(Squad, BotLeasePurpose.Emergency, exact, mission: true);
				var inClaimedSet = false; // the Emergency window: the heartbeat has not listed the unit yet
				if (inClaimedSet | BotMissionLease.ReleasesUnlisted(l))
					BotMissionLease.EndOwned(l, null, Squad, BotLeasePurpose.Squad);

				Assert.That(l.LeaseOf(null) == null, Is.EqualTo(exact), exact ? "row on: ended at once" : "row off: kept until it expires (master)");
			}
		}

		// ---- the five sites ----------------------------------------------------------------------------------------------------------------------------

		[Test]
		public void TheFiveSquadSitesReleaseThroughEndOwned()
		{
			var main = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.cs");
			var agg = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.AggTeam.cs");
			var pressure = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.PressureDirector.cs");

			// Sites 1, 3, 5: the claimed set is always updated ('|', not '||'), and with the row on the release runs for a unit the set does not name yet.
			Assert.That(agg, Does.Contain("if (leases != null && u.Actor != null && (claimedBySquads.Remove(u.Actor) | BotMissionLease.ReleasesUnlisted(leases)))\n\t\t\t\t\t\t\tif (!kept)\n\t\t\t\t\t\t\t\tBotMissionLease.EndOwned(leases, u.Actor, LeaseOwner, BotLeasePurpose.Squad);"));
			Assert.That(main, Does.Contain("if (u.Actor != null && (claimedBySquads.Remove(u.Actor) | BotMissionLease.ReleasesUnlisted(leases)))"));
			Assert.That(pressure, Does.Contain("if (leases != null && (m.claimedBySquads.Remove(u.Actor) | BotMissionLease.ReleasesUnlisted(leases)))\n\t\t\t\t\t\tif (!kept)\n\t\t\t\t\t\t\tBotMissionLease.EndOwned(leases, u.Actor, SquadManagerBotModuleCA.LeaseOwner, BotLeasePurpose.Squad);"));

			Assert.That(pressure, Does.Contain("var kept = m.RemoveFromSquad(squad, u, keepLease: true);"));

			// Sites 2 and 4 were never gated by the set.
			Assert.That(main, Does.Contain("BotMissionLease.EndOwned(leases, a, LeaseOwner, BotLeasePurpose.Squad);\n\t\t\t\tdoor?.HeartbeatReleased();"));
			Assert.That(main, Does.Contain("BotMissionLease.EndOwned(leases, u.Actor, LeaseOwner, BotLeasePurpose.Squad);\n\t\t\t\tclaimedBySquads.Remove(u.Actor);"));

			Assert.That((Count(main, "BotMissionLease.EndOwned("), Count(agg, "BotMissionLease.EndOwned("), Count(pressure, "BotMissionLease.EndOwned(")), Is.EqualTo((3, 1, 1)));

			// No purpose-bound release is left in any squad manager partial.
			var dir = Path.Combine(AppContext.BaseDirectory, "source", "mods", "CA", "Traits", "BotModules");
			var partials = Directory.GetFiles(dir, "SquadManagerBotModuleCA*.cs");
			Assert.That(partials.Length, Is.GreaterThan(3), "the partial files are in the test's source copy");
			foreach (var f in partials)
				Assert.That(Count(File.ReadAllText(f), "BotMissionLease.End("), Is.Zero, Path.GetFileName(f));
		}

		[Test]
		public void TheStalematePlanKeepsItsPurposeBoundRelease()
		{
			// It releases only claims it acquired, and it only ever acquires Squad leases: the purpose check is the right guard there.
			var plan = Source("mods/CA/Traits/BotModules/Squads/StalemateLeasePlanCA.cs");
			Assert.That(Count(plan, "BotMissionLease.End(leases, acquired[i], owner, BotLeasePurpose.Squad);"), Is.EqualTo(1));
			Assert.That(plan, Does.Not.Contain("EndOwned").And.Not.Contain("EndHeld"));
		}

		[Test]
		public void TheSeamReadsOneFlagForTheReleaseAndForTheGate()
		{
			var seam = Source("mods/CA/Traits/BotModules/BotMissionLease.cs");
			Assert.That(seam, Does.Contain("if (leases.ExactReleases)\n\t\t\t\tEndHeld(leases, actor, owner);\n\t\t\telse\n\t\t\t\tEnd(leases, actor, owner, legacyPurpose);"));
			Assert.That(seam, Does.Contain("public static bool ReleasesUnlisted(IBotUnitLeases leases) => leases != null && leases.ExactReleases;"));
		}
	}
}
