#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// UBA-SQUAD-01 S2: the member list and the squad roster that replace List&lt;T&gt; in the squad code. They must behave
	/// exactly as the lists they replace, and tell the membership book about every write of a squad that is in the roster.
	/// Pure: items are small objects with a string key.
	/// </summary>
	[TestFixture]
	public class SquadMemberListTest
	{
		sealed class Unit
		{
			public string Key;
			public Unit(string key) { Key = key; }
		}

		sealed class Squad
		{
			public readonly SquadMemberList<Unit, string> Units = new(u => u.Key);
			public Squad(SquadMembershipBook<string, object> book) { Units.Bind(book); }
		}

		static SquadRoster<Squad> Roster() => new(s => s.Units.Record(), s => s.Units.Forget());

		[Test]
		public void NothingIsRecordedBeforeTheSquadEntersTheRoster()
		{
			var book = new SquadMembershipBook<string, object>();
			var squad = new Squad(book);
			squad.Units.Add(new Unit("a"));
			Assert.That(book.Count, Is.EqualTo(0), "a squad that is never entered leaves no reference in the book");

			var roster = Roster();
			roster.Add(squad);
			Assert.That(book.Contains("a", squad.Units), "entering records what it holds");
			squad.Units.Add(new Unit("b"));
			Assert.That(book.Count, Is.EqualTo(2));
			Assert.That(book.Mismatches(squad.Units, squad.Units.Keys()), Is.EqualTo(0));
		}

		[Test]
		public void LeavingTheRosterDropsTheMembersAndKeepsTheList()
		{
			var book = new SquadMembershipBook<string, object>();
			var roster = Roster();
			var squad = new Squad(book);
			roster.Add(squad);
			squad.Units.AddRange(new[] { new Unit("a"), new Unit("b") });
			Assert.That(roster.Remove(squad), Is.True);
			Assert.That(book.Count, Is.EqualTo(0));
			Assert.That(squad.Units.Count, Is.EqualTo(2), "the list is untouched");
			squad.Units.Add(new Unit("c"));
			Assert.That(book.Count, Is.EqualTo(0), "writes of a dissolved squad are not recorded");

			roster.Add(squad);
			Assert.That(book.Count, Is.EqualTo(3), "re-entering records all of them again");
		}

		[Test]
		public void EveryWriteFormKeepsTheBookEqualToTheList()
		{
			var book = new SquadMembershipBook<string, object>();
			var roster = Roster();
			var squad = new Squad(book);
			roster.Add(squad);
			var a = new Unit("a");
			var b = new Unit("b");
			var c = new Unit("c");
			var d = new Unit("d");

			squad.Units.Add(a);
			squad.Units.AddRange(new[] { b, c });
			squad.Units.Insert(0, d);
			Assert.That(squad.Units.Select(u => u.Key), Is.EqualTo(new[] { "d", "a", "b", "c" }));
			Assert.That(book.Mismatches(squad.Units, squad.Units.Keys()), Is.EqualTo(0));

			Assert.That(squad.Units.Remove(b), Is.True);
			Assert.That(squad.Units.Remove(b), Is.False);
			squad.Units.RemoveAt(0);
			Assert.That(squad.Units.Select(u => u.Key), Is.EqualTo(new[] { "a", "c" }));
			Assert.That(book.Mismatches(squad.Units, squad.Units.Keys()), Is.EqualTo(0));
			Assert.That(book.Count, Is.EqualTo(2));

			squad.Units[1] = b;
			Assert.That(book.Contains("b", squad.Units) && !book.Contains("c", squad.Units));

			Assert.That(squad.Units.RemoveAll(u => u.Key == "a"), Is.EqualTo(1));
			Assert.That(book.Mismatches(squad.Units, squad.Units.Keys()), Is.EqualTo(0));

			squad.Units.Clear();
			Assert.That(squad.Units.Count, Is.EqualTo(0));
			Assert.That(book.Count, Is.EqualTo(0));
		}

		[Test]
		public void AnItemWithoutAKeyIsKeptAndNotRecorded()
		{
			var book = new SquadMembershipBook<string, object>();
			var roster = Roster();
			var squad = new Squad(book);
			roster.Add(squad);
			var blank = new Unit(null);
			squad.Units.Add(blank);
			Assert.That(squad.Units.Count, Is.EqualTo(1));
			Assert.That(book.Count, Is.EqualTo(0));
			Assert.That(squad.Units.Remove(blank), Is.True);
		}

		[Test]
		public void AUnitHeldTwiceInOneListStaysRecordedUntilTheLastEntryLeaves()
		{
			var book = new SquadMembershipBook<string, object>();
			var roster = Roster();
			var squad = new Squad(book);
			roster.Add(squad);
			var a = new Unit("a");
			squad.Units.Add(a);
			squad.Units.Add(a);
			squad.Units.Remove(a);
			Assert.That(book.Contains("a", squad.Units), "one entry is left in the list");
			squad.Units.Remove(a);
			Assert.That(book.Contains("a", squad.Units), Is.False);
		}

		[Test]
		public void AMoveBetweenTwoSquadsIsSeenAsOneDoubleStep()
		{
			var book = new SquadMembershipBook<string, object>();
			var roster = Roster();
			var from = new Squad(book);
			var to = new Squad(book);
			roster.Add(from);
			roster.Add(to);
			var a = new Unit("a");
			from.Units.Add(a);
			to.Units.Add(a);
			Assert.That(book.DoubledNow, Is.EqualTo(1));
			from.Units.Remove(a);
			Assert.That(book.DoubledNow, Is.EqualTo(0));
			Assert.That(book.TryGet("a", out var held) && ReferenceEquals(held, to.Units));
		}

		[Test]
		public void RemoveAllCallsThePredicateOncePerItemInOrderAndAllowsNesting()
		{
			var book = new SquadMembershipBook<string, object>();
			var roster = Roster();
			var squad = new Squad(book);
			var other = new Squad(book);
			roster.Add(squad);
			roster.Add(other);
			squad.Units.AddRange("abcde".Select(ch => new Unit(ch.ToString())));
			other.Units.AddRange("xyz".Select(ch => new Unit(ch.ToString())));

			var seen = new List<string>();
			var removed = squad.Units.RemoveAll(u =>
			{
				seen.Add(u.Key);

				// A predicate with a side effect on another tracked list, as the lease heartbeat has.
				if (u.Key == "c")
					other.Units.RemoveAll(o => o.Key != "y");

				return u.Key is "b" or "d";
			});

			Assert.That(removed, Is.EqualTo(2));
			Assert.That(seen, Is.EqualTo(new[] { "a", "b", "c", "d", "e" }));
			Assert.That(squad.Units.Select(u => u.Key), Is.EqualTo(new[] { "a", "c", "e" }));
			Assert.That(other.Units.Select(u => u.Key), Is.EqualTo(new[] { "y" }));
			Assert.That(book.Mismatches(squad.Units, squad.Units.Keys()), Is.EqualTo(0));
			Assert.That(book.Mismatches(other.Units, other.Units.Keys()), Is.EqualTo(0));
		}

		[Test]
		public void ARandomSequenceBehavesAsAPlainListAndTheBookFollows()
		{
			// The tracked list against List<T> itself, operation by operation. Fixed seed.
			var rng = new Random(20261205);
			var book = new SquadMembershipBook<string, object>();
			var roster = Roster();
			var squad = new Squad(book);
			roster.Add(squad);
			var model = new List<Unit>();
			var pool = Enumerable.Range(0, 30).Select(i => new Unit("u" + i)).ToArray();
			for (var step = 0; step < 20000; step++)
			{
				var u = pool[rng.Next(pool.Length)];
				switch (rng.Next(12))
				{
					case 0:
						model.Clear();
						squad.Units.Clear();
						break;
					case 1:
						var cut = rng.Next(3);
						Assert.That(squad.Units.RemoveAll(x => x.Key.Length % 3 == cut), Is.EqualTo(model.RemoveAll(x => x.Key.Length % 3 == cut)));
						break;
					case 2:
					case 3:
					case 4:
						Assert.That(squad.Units.Remove(u), Is.EqualTo(model.Remove(u)));
						break;
					case 5:
						if (model.Count > 0)
						{
							var at = rng.Next(model.Count);
							model.RemoveAt(at);
							squad.Units.RemoveAt(at);
						}

						break;
					case 6:
						var many = new[] { u, pool[rng.Next(pool.Length)] };
						model.AddRange(many);
						squad.Units.AddRange(many);
						break;
					default:
						if (!model.Contains(u))
						{
							model.Add(u);
							squad.Units.Add(u);
						}

						break;
				}

				Assert.That(squad.Units.Count, Is.EqualTo(model.Count));
				if (step % 250 != 0)
					continue;

				Assert.That(squad.Units.SequenceEqual(model), "same items in the same order");
				Assert.That(squad.Units.IndexOf(u), Is.EqualTo(model.IndexOf(u)));

				// A unit held twice and removed once by a RemoveAll is the one documented early drop; this sequence removes
				// every entry of a key in one RemoveAll (the predicate reads the key only), so the book stays exact.
				Assert.That(book.Mismatches(squad.Units, squad.Units.Keys()), Is.EqualTo(0));
			}
		}

		[Test]
		public void TheRosterBehavesAsAListAndReportsEnterAndLeaveOnce()
		{
			var book = new SquadMembershipBook<string, object>();
			var entered = new List<Squad>();
			var left = new List<Squad>();
			var roster = new SquadRoster<Squad>(entered.Add, left.Add);
			var a = new Squad(book);
			var b = new Squad(book);
			var c = new Squad(book);
			roster.Add(a);
			roster.Add(b);
			roster.Add(c);
			Assert.That(roster.Count, Is.EqualTo(3));
			Assert.That(roster.IndexOf(b), Is.EqualTo(1));
			Assert.That(roster.Contains(c));

			var seen = new List<Squad>();
			Assert.That(roster.RemoveAll(s =>
			{
				seen.Add(s);
				return ReferenceEquals(s, b);
			}), Is.EqualTo(1));
			Assert.That(seen, Is.EqualTo(new[] { a, b, c }));
			Assert.That(left, Is.EqualTo(new[] { b }));
			Assert.That(roster.Remove(b), Is.False);
			Assert.That(left.Count, Is.EqualTo(1), "a failed remove reports nothing");

			roster.Clear();
			Assert.That(left, Is.EqualTo(new[] { b, a, c }));
			Assert.That(roster.Count, Is.EqualTo(0));
			Assert.That(entered, Is.EqualTo(new[] { a, b, c }));
		}
	}
}
