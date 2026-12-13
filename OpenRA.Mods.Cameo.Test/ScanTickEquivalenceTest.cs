#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// Orchestrator 12-13: admit/reject equivalence fixture for the per-candidate scans. The tick snapshot path (BuildLimitTallyCA and
	// TickCacheCA) must give the same build-limit count, and so the same admit and reject through the real UpgradeServiceCA.ChooseBelowLimit,
	// as the per-candidate world walk it replaced. The owner predicates (a.Owner == player) stay in the unit builder and are pinned by
	// source text in PerfUbScanTickTest; this fixture carries them as flags. Static fixture: run at the gate, not compiled here.
	[TestFixture]
	public sealed class ScanTickEquivalenceTest
	{
		static readonly string[] Names = { "mortar", "rocket", "tank", "medic", "unknown" };

		sealed class Reserver
		{
			public bool Own;
			public Func<string, int> Reserved;
		}

		sealed class State
		{
			public readonly List<(string Name, bool Own)> Owned = new();
			public readonly List<(bool Own, List<string> Items)> Queues = new();
			public readonly List<Reserver> Reservers = new();
		}

		// The per-candidate walk the change replaced: owned, queued and reserved are read for this name at every candidate.
		static int WalkCount(State s, string name)
		{
			var owned = s.Owned.Count(a => a.Own && a.Name == name);
			var queued = s.Queues.Where(q => q.Own).Sum(q => q.Items.Count(i => i == name));
			var reserved = s.Reservers.Where(r => r.Own).Sum(r => r.Reserved(name));
			return owned + queued + reserved;
		}

		// The tick snapshot path: the tally is built once per tick, read per candidate, and the reservations are summed live.
		static Func<string, int> TallyCountOf(State s)
		{
			var tally = new Dictionary<string, int>(StringComparer.Ordinal);
			foreach (var a in s.Owned)
				if (a.Own)
					BuildLimitTallyCA.CountOwned(tally, a.Name);

			foreach (var q in s.Queues)
				if (q.Own)
					foreach (var item in q.Items)
						BuildLimitTallyCA.CountOwned(tally, item);

			return name =>
			{
				var reserved = 0;
				foreach (var r in s.Reservers)
					if (r.Own)
						reserved += r.Reserved(name);

				return BuildLimitTallyCA.CountFor(tally, name, reserved);
			};
		}

		static int LimitOf(string name, int mortarLimit) => name switch
		{
			"mortar" => mortarLimit,
			"rocket" => 2,
			"tank" => 0, // unlimited: the limit is read first and an unlimited item never reads its count
			_ => 5,
		};

		static UpgradeServiceCA.Candidate[] Candidates() => new[]
		{
			new UpgradeServiceCA.Candidate("mortar", 300, 2),
			new UpgradeServiceCA.Candidate("rocket", 400, 1),
			new UpgradeServiceCA.Candidate("tank", 800, 3),
			new UpgradeServiceCA.Candidate("medic", 200, 0),
		};

		static IEnumerable<State> Fixtures()
		{
			// A: the mortar counts 4 (two owned, one queued, one reserved); the other owner's mortars, queue and reservation do not count
			var a = new State();
			a.Owned.Add(("mortar", true));
			a.Owned.Add(("mortar", true));
			a.Owned.Add(("mortar", false));
			a.Owned.Add(("tank", true));
			a.Queues.Add((true, new List<string> { "mortar" }));
			a.Queues.Add((false, new List<string> { "mortar", "rocket" }));
			a.Reservers.Add(new Reserver { Own = true, Reserved = n => n == "mortar" ? 1 : 0 });
			a.Reservers.Add(new Reserver { Own = false, Reserved = n => n == "mortar" ? 5 : 0 });
			yield return a;

			// B: nothing built, nothing queued, nothing reserved
			yield return new State();

			// C: a busy base: the mortar counts 5 owned + 2 queued + 3 reserved = 10
			var c = new State();
			for (var i = 0; i < 5; i++)
				c.Owned.Add(("mortar", true));

			c.Queues.Add((true, new List<string> { "mortar", "mortar", "rocket" }));
			c.Reservers.Add(new Reserver { Own = true, Reserved = n => n == "mortar" ? 3 : 0 });
			yield return c;

			// D: only other owners' items: every own count is 0
			var d = new State();
			d.Owned.Add(("mortar", false));
			d.Owned.Add(("tank", false));
			d.Queues.Add((false, new List<string> { "mortar" }));
			d.Reservers.Add(new Reserver { Own = false, Reserved = n => 2 });
			yield return d;
		}

		[Test]
		public void TheMortarCountIsTheSameThroughTheTallyAsThroughTheWalk()
		{
			var a = Fixtures().First();
			Assert.That(WalkCount(a, "mortar"), Is.EqualTo(4), "2 owned + 1 queued + 1 reserved; the other owners' items are excluded");
			Assert.That(TallyCountOf(a)("mortar"), Is.EqualTo(4));
		}

		[Test]
		public void TheTallyCountEqualsTheWalkForEveryNameInEveryFixture()
		{
			foreach (var s in Fixtures())
			{
				var tallyOf = TallyCountOf(s);
				foreach (var name in Names)
					Assert.That(tallyOf(name), Is.EqualTo(WalkCount(s, name)), name);
			}
		}

		[Test]
		public void ChooseBelowLimitAdmitsAndRefusesTheSameCandidatesOnBothPaths()
		{
			var candidates = Candidates();
			var excluded = new HashSet<string>();
			foreach (var s in Fixtures())
			{
				var tallyOf = TallyCountOf(s);
				for (var mortarLimit = 0; mortarLimit <= 6; mortarLimit++)
				{
					Func<string, int> limitOf = name => LimitOf(name, mortarLimit);
					var walk = UpgradeServiceCA.ChooseBelowLimit(candidates, excluded, false, limitOf, name => WalkCount(s, name));
					var tally = UpgradeServiceCA.ChooseBelowLimit(candidates, excluded, false, limitOf, tallyOf);
					Assert.That(tally, Is.EqualTo(walk), "mortar limit " + mortarLimit);
				}
			}
		}

		[Test]
		public void TheRefusalIsNotVacuous_TheMortarAtItsLimitIsRefusedAndBelowItIsAdmitted()
		{
			var a = Fixtures().First();
			var mortarOnly = new[] { new UpgradeServiceCA.Candidate("mortar", 300, 2) };
			var excluded = new HashSet<string>();
			var tallyOf = TallyCountOf(a);
			Assert.That(UpgradeServiceCA.ChooseBelowLimit(mortarOnly, excluded, false, n => 4, tallyOf), Is.EqualTo(-1), "count 4 at limit 4: refused");
			Assert.That(UpgradeServiceCA.ChooseBelowLimit(mortarOnly, excluded, false, n => 5, tallyOf), Is.EqualTo(0), "count 4 below limit 5: admitted");
		}

		[Test]
		public void ATickCacheComputesOncePerTickAndAgainOnTheNextTick()
		{
			var cache = new TickCacheCA<List<string>>();
			var computes = 0;
			List<string> Compute()
			{
				computes++;
				return new List<string> { "x" };
			}

			var first = cache.Get(10, Compute);
			Assert.That(cache.Get(10, Compute), Is.SameAs(first));
			Assert.That(computes, Is.EqualTo(1));

			Assert.That(cache.Get(11, Compute), Is.Not.SameAs(first));
			Assert.That(computes, Is.EqualTo(2));
		}

		[Test]
		public void ACachedAircraftListEqualsAFreshWalkAtEveryTickBoundary()
		{
			var names = new List<string> { "zero", "one" };
			var cache = new TickCacheCA<List<string>>();
			List<string> Walk() => new List<string>(names);

			var tick10 = cache.Get(10, Walk);
			Assert.That(tick10, Is.EqualTo(new[] { "zero", "one" }));

			// a change inside tick 10 is not seen until tick 11: the snapshot caveat, pinned here
			names.Add("two");
			Assert.That(cache.Get(10, Walk), Is.SameAs(tick10));
			Assert.That(cache.Get(11, Walk), Is.EqualTo(new[] { "zero", "one", "two" }), "the next tick reads the live walk again");
		}

		[Test]
		public void TheEnemyThreatCountIsCachedPerTickLikeTheLists()
		{
			var enemy = new TickCacheCA<int>();
			Assert.That(enemy.Get(4, () => 3), Is.EqualTo(3));
			Assert.That(enemy.Get(4, () => 9), Is.EqualTo(3));
			Assert.That(enemy.Get(5, () => 9), Is.EqualTo(9));
		}

		// B1: a reset drops the value, so the same tick computes again (UB's own tick starts with a reset).
		[Test]
		public void AResetDropsTheTickValueSoTheSameTickComputesAgain()
		{
			var cache = new TickCacheCA<int>();
			Assert.That(cache.Get(7, () => 2), Is.EqualTo(2));
			cache.Reset();
			Assert.That(cache.Get(7, () => 5), Is.EqualTo(5), "a reset makes the same tick read again");
		}

		// B2 (Orchestrator 12-13): the tally helper against the old count formula on seeded random inputs. The old formula counted, per name,
		// the owned actors, the queued items and the reservations; the tally holds the first two per name and the reservations are summed live.
		[Test]
		public void TheTallyHelperEqualsTheOldFormulaOnRandomInputs()
		{
			var random = new Random(20261213);
			var checkedNames = Names.Concat(new[] { "absent" }).ToArray();
			for (var round = 0; round < 2000; round++)
			{
				var owned = new List<string>();
				for (var i = random.Next(0, 12); i > 0; i--)
					owned.Add(Names[random.Next(Names.Length)]);

				var queued = new List<string>();
				for (var i = random.Next(0, 8); i > 0; i--)
					queued.Add(Names[random.Next(Names.Length)]);

				// two reservers, each with a random count per name
				var reservers = new Dictionary<string, int>[2];
				for (var j = 0; j < reservers.Length; j++)
				{
					reservers[j] = new Dictionary<string, int>(StringComparer.Ordinal);
					foreach (var name in checkedNames)
						reservers[j][name] = random.Next(0, 4);
				}

				var tally = new Dictionary<string, int>(StringComparer.Ordinal);
				foreach (var item in owned)
					BuildLimitTallyCA.CountOwned(tally, item);

				foreach (var item in queued)
					BuildLimitTallyCA.CountOwned(tally, item);

				foreach (var name in checkedNames)
				{
					var reserved = reservers.Sum(r => r[name]);
					var oldFormula = owned.Count(n => n == name) + queued.Count(n => n == name) + reserved;
					Assert.That(BuildLimitTallyCA.CountFor(tally, name, reserved), Is.EqualTo(oldFormula), "round " + round + " name " + name);
				}
			}
		}
	}
}
