#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// UBA-SQUAD-01 S3 (switch SquadLeaseMembership): the membership book tells the lease door when a unit enters its first
	/// squad and leaves its last one, and the door claims and releases the squad lease at that moment. Pure: units are small
	/// objects with a string key, the registry is a dictionary of holder names.
	/// </summary>
	[TestFixture]
	public class SquadLeaseDoorTest
	{
		const string Me = "squads";

		sealed class Unit
		{
			public string Key;
			public Unit(string key) { Key = key; }
		}

		// M2-e S3: the book's container type is ISquadMemberContainer<string>; a bare container for the book-only test (no list, so nothing to defer).
		sealed class Holder : ISquadMemberContainer<string>
		{
			public void DeferRemoval(string key) { }
		}

		sealed class Squad
		{
			public readonly SquadMemberList<Unit, string> Units = new(u => u.Key);
			public Squad(SquadMembershipBook<string, ISquadMemberContainer<string>> book) { Units.Bind(book); }
		}

		sealed class Rig
		{
			public readonly SquadMembershipBook<string, ISquadMemberContainer<string>> Book = new();
			public readonly Dictionary<string, string> Holder = new();
			public readonly HashSet<string> Claimed = new();
			public readonly SquadRoster<Squad> Roster = new(s => s.Units.Record(), s => s.Units.Forget());
			public readonly SquadLeaseDoor<string> Door;
			public readonly List<string> Calls = new();

			public Rig(bool on = true)
			{
				Door = new SquadLeaseDoor<string>(Claimed, Claim, Release);
				if (on)
				{
					Book.Entered = Door.Entered;
					Book.Left = Door.Left;
				}
			}

			bool Claim(string key)
			{
				Calls.Add("claim " + key);
				if (Holder.TryGetValue(key, out var h) && h != Me)
					return false;

				Holder[key] = Me;
				return true;
			}

			void Release(string key)
			{
				Calls.Add("release " + key);
				if (Holder.TryGetValue(key, out var h) && h == Me)
					Holder.Remove(key);
			}

			public Squad NewSquad()
			{
				var s = new Squad(Book);
				Roster.Add(s);
				return s;
			}
		}

		[Test]
		public void TheBookTellsOnlyTheFirstEntryAndTheLastExit()
		{
			var book = new SquadMembershipBook<string, ISquadMemberContainer<string>>();
			var log = new List<string>();
			book.Entered = k => log.Add("+" + k);
			book.Left = k => log.Add("-" + k);
			ISquadMemberContainer<string> a = new Holder(), b = new Holder();

			book.Add("u", a);
			book.Add("u", a);
			book.Add("u", b);
			Assert.That(log, Is.EqualTo(new[] { "+u" }), "a second container is not a new entry");

			book.Remove("u", a);
			Assert.That(log, Is.EqualTo(new[] { "+u" }), "one container still holds it");
			Assert.That(book.Remove("u", a), Is.False);
			book.Remove("u", b);
			Assert.That(log, Is.EqualTo(new[] { "+u", "-u" }));

			book.Add("v", a);
			book.Add("v", b);
			book.Add("w", a);
			Assert.That(book.Clear(a), Is.EqualTo(2));
			Assert.That(log, Is.EqualTo(new[] { "+u", "-u", "+v", "+w", "-w" }), "v is still in b");
			Assert.That(book.Forget("v"), Is.EqualTo(1));
			Assert.That(book.Forget("v"), Is.EqualTo(0));
			Assert.That(log[^1], Is.EqualTo("-v"));
			Assert.That(log.Count, Is.EqualTo(6), "forgetting an unknown unit tells nothing");
		}

		[Test]
		public void WithNoListenerTheBookMakesNoCall()
		{
			var rig = new Rig(on: false);
			var s = rig.NewSquad();
			var u = new Unit("a");
			s.Units.Add(u);
			s.Units.Remove(u);
			Assert.That(rig.Calls, Is.Empty, "switch off: no registry call from a list write");
			Assert.That(rig.Book.Adds, Is.EqualTo(1));
		}

		[Test]
		public void AUnitIsClaimedOnEnteringASquadAndReleasedOnLeaving()
		{
			var rig = new Rig();
			var s = rig.NewSquad();
			var u = new Unit("a");
			s.Units.Add(u);
			Assert.That(rig.Holder["a"], Is.EqualTo(Me));
			Assert.That(rig.Claimed, Does.Contain("a"));

			s.Units.Remove(u);
			Assert.That(rig.Holder.ContainsKey("a"), Is.False);
			Assert.That(rig.Claimed, Is.Empty);
			Assert.That(rig.Calls, Is.EqualTo(new[] { "claim a", "release a" }));
			Assert.That((rig.Door.Claims, rig.Door.Releases, rig.Door.Refused, rig.Door.Bypass), Is.EqualTo((1, 1, 0, 0)));
		}

		[Test]
		public void ASquadIsClaimedWhenItEntersTheRosterAndReleasedWhenItLeaves()
		{
			var rig = new Rig();
			var s = new Squad(rig.Book);
			s.Units.Add(new Unit("a"));
			s.Units.Add(new Unit("b"));
			Assert.That(rig.Calls, Is.Empty, "a squad outside the roster holds no lease");

			rig.Roster.Add(s);
			Assert.That(rig.Claimed, Is.EquivalentTo(new[] { "a", "b" }));

			rig.Roster.Remove(s);
			Assert.That(rig.Claimed, Is.Empty);
			Assert.That(rig.Holder, Is.Empty);
			Assert.That(s.Units.Count, Is.EqualTo(2), "the dissolved squad keeps its list");
		}

		[Test]
		public void AMoveBetweenSquadsWrittenAddThenRemoveKeepsTheLease()
		{
			var rig = new Rig();
			var from = rig.NewSquad();
			var to = rig.NewSquad();
			var u = new Unit("a");
			from.Units.Add(u);
			to.Units.Add(u);
			from.Units.Remove(u);
			Assert.That(rig.Calls, Is.EqualTo(new[] { "claim a" }), "no release and no second claim");
			Assert.That(rig.Holder["a"], Is.EqualTo(Me));

			// Written remove-then-add it is a release and a new claim in the same call chain.
			to.Units.Remove(u);
			from.Units.Add(u);
			Assert.That(rig.Calls, Is.EqualTo(new[] { "claim a", "release a", "claim a" }));
			Assert.That(rig.Holder["a"], Is.EqualTo(Me));
		}

		[Test]
		public void RemoveAllAndClearReleaseEveryUnitThatLeft()
		{
			var rig = new Rig();
			var s = rig.NewSquad();
			foreach (var k in new[] { "a", "b", "c" })
				s.Units.Add(new Unit(k));

			s.Units.RemoveAll(u => u.Key != "b");
			Assert.That(rig.Claimed, Is.EquivalentTo(new[] { "b" }));
			s.Units.Clear();
			Assert.That(rig.Claimed, Is.Empty);
			Assert.That(rig.Holder, Is.Empty);
			Assert.That(rig.Door.Releases, Is.EqualTo(3));
		}

		[Test]
		public void AUnitHeldTwiceInOneListIsReleasedWithItsLastEntry()
		{
			var rig = new Rig();
			var s = rig.NewSquad();
			var u = new Unit("a");
			s.Units.Add(u);
			s.Units.Add(u);
			s.Units.Remove(u);
			Assert.That(rig.Claimed, Does.Contain("a"));
			s.Units.Remove(u);
			Assert.That(rig.Claimed, Is.Empty);
			Assert.That(rig.Calls, Is.EqualTo(new[] { "claim a", "release a" }));
		}

		[Test]
		public void ARefusedUnitStaysInTheListAndIsNeverReleasedByTheDoor()
		{
			var rig = new Rig();
			rig.Holder["a"] = "engineers";
			var s = rig.NewSquad();
			var u = new Unit("a");
			s.Units.Add(u);
			Assert.That(s.Units.Count, Is.EqualTo(1), "a list write cannot fail: the heartbeat hands the unit off");
			Assert.That(rig.Claimed, Is.Empty);
			Assert.That((rig.Door.Refused, rig.Door.RefusedNow), Is.EqualTo((1, 1)));

			s.Units.Remove(u);
			Assert.That(rig.Holder["a"], Is.EqualTo("engineers"), "the other owner's lease is not touched");
			Assert.That(rig.Calls, Is.EqualTo(new[] { "claim a" }));
			Assert.That(rig.Door.RefusedNow, Is.EqualTo(0));
		}

		[Test]
		public void TheHeartbeatCountsWhatTheDoorMissed()
		{
			var rig = new Rig();
			rig.Holder["late"] = "engineers";
			var s = rig.NewSquad();
			s.Units.Add(new Unit("seen"));
			s.Units.Add(new Unit("late"));

			// A member the door claimed: a renewal, nothing counted.
			rig.Door.HeartbeatClaimed("seen");
			Assert.That((rig.Door.Bypass, rig.Door.LateClaims), Is.EqualTo((0, 0)));

			// The other owner let go and the heartbeat claimed the refused member: late, not a bypass.
			rig.Door.HeartbeatClaimed("late");
			rig.Claimed.Add("late");
			Assert.That((rig.Door.Bypass, rig.Door.LateClaims, rig.Door.RefusedNow), Is.EqualTo((0, 1, 0)));

			// A member the door never saw, and a release the door never made.
			rig.Door.HeartbeatClaimed("unseen");
			rig.Door.HeartbeatReleased();
			Assert.That(rig.Door.Bypass, Is.EqualTo(2));

			rig.Holder["gone"] = "engineers";
			s.Units.Add(new Unit("gone"));
			rig.Door.HeartbeatHandedOff("gone");
			Assert.That(rig.Door.RefusedNow, Is.EqualTo(0));
			Assert.That(rig.Door.CountersDetail(), Is.EqualTo("door_claims=1;door_refused=2;door_releases=0;door_late=1;door_bypass=2;door_moves=0;door_refused_now=0"));
		}

		[Test]
		public void AReleaseMadeElsewhereIsNotRepeatedByTheDoor()
		{
			var rig = new Rig();
			var s = rig.NewSquad();
			var u = new Unit("a");
			s.Units.Add(u);

			// The older release sites (dismiss, detach) drop the unit from the shared set and release it themselves.
			rig.Claimed.Remove("a");
			rig.Holder.Remove("a");
			s.Units.Remove(u);
			Assert.That(rig.Calls, Is.EqualTo(new[] { "claim a" }));
			Assert.That(rig.Door.Releases, Is.EqualTo(0));
		}

		// The real lease table (tokens = generations), so a replaced token or an ended lease cannot hide.
		sealed class TokenRig
		{
			public readonly SquadMembershipBook<string, ISquadMemberContainer<string>> Book = new();
			public readonly BotLeaseTable<string> Table = new(enforceGenerations: true);
			public readonly HashSet<string> Claimed = new();
			public readonly SquadRoster<Squad> Roster = new(s => s.Units.Record(), s => s.Units.Forget());
			public readonly SquadLeaseDoor<string> Door;
			public readonly List<string> Ended = new();
			public int Now = 100;

			public TokenRig()
			{
				Door = new SquadLeaseDoor<string>(Claimed,
					k => Table.TryClaim(k, Me, BotLeasePurpose.Squad, Now, 200),
					k => Table.Release(k, Me));
				Book.Entered = Door.Entered;
				Book.Left = Door.Left;
				Table.OnEnded += e => Ended.Add(e.Key + ":" + e.Reason + ":" + e.Generation);
			}

			public long Token(string key) => Table.LeaseOf(key, Now)?.Generation ?? 0L;
			public string Owner(string key) => Table.LeaseOf(key, Now)?.Owner;

			public Squad NewSquad(params Unit[] units)
			{
				var s = new Squad(Book);
				foreach (var u in units)
					s.Units.Add(u);

				Roster.Add(s);
				return s;
			}
		}

		[Test]
		public void TheSplitOffMoveKeepsTheLeaseTokenAndNeverLeavesTheUnitUnowned()
		{
			// SquadMoves.SplitOff is the code TeamLeadSplitOff runs: out of the source, into the new squad, then the squad into the roster.
			var rig = new TokenRig();
			Unit a = new("a"), b = new("b"), c = new("c");
			var source = rig.NewSquad(a, b, c);
			var before = new[] { rig.Token("a"), rig.Token("b"), rig.Token("c") };
			Assert.That(before, Is.All.GreaterThan(0));

			// Every exit and entry of the move is checked while it happens: the unit is ours, under the same token.
			var seen = 0;
			rig.Book.Entered += k => { seen++; Assert.That((rig.Owner(k), rig.Token(k)), Is.EqualTo((Me, before[k[0] - 'a'])), "entered " + k); };
			rig.Book.Left += k => { seen++; Assert.That((rig.Owner(k), rig.Token(k)), Is.EqualTo((Me, before[k[0] - 'a'])), "left " + k); };

			rig.Now = 130;
			var half = new Squad(rig.Book);
			SquadMoves.SplitOff(rig.Door, rig.Roster, source.Units, half, half.Units, new[] { c, b });

			Assert.That(seen, Is.EqualTo(4), "two units left their last squad and entered one again");
			Assert.That(rig.Ended, Is.Empty, "no lease ended: never released, so never unowned");
			Assert.That(new[] { rig.Token("a"), rig.Token("b"), rig.Token("c") }, Is.EqualTo(before), "no token was replaced");
			Assert.That(rig.Table.Admits("b", Me, before[1], rig.Now), "an order carrying the old token is still admitted");
			Assert.That(rig.Claimed, Is.EquivalentTo(new[] { "a", "b", "c" }));
			Assert.That((rig.Door.Moves, rig.Door.Claims, rig.Door.Releases), Is.EqualTo((2, 3, 0)));
			Assert.That(half.Units.ConvertAll(u => u.Key), Is.EqualTo(new[] { "c", "b" }), "the list writes are the old ones");
			Assert.That(source.Units.ConvertAll(u => u.Key), Is.EqualTo(new[] { "a" }));
			Assert.That(rig.Roster.Count, Is.EqualTo(2));
		}

		[Test]
		public void TheSameWritesWithoutTheMoveReplaceTheToken()
		{
			// The control for the test above: the S3 fault Sol found (8ad31d48). It proves that test can fail.
			var rig = new TokenRig();
			Unit a = new("a"), b = new("b");
			var source = rig.NewSquad(a, b);
			var before = rig.Token("b");

			var half = new Squad(rig.Book);
			source.Units.Remove(b);
			Assert.That(rig.Owner("b"), Is.Null, "unowned between the two writes");
			half.Units.Add(b);
			rig.Roster.Add(half);

			Assert.That(rig.Token("b"), Is.Not.EqualTo(before));
			Assert.That(rig.Ended, Is.EqualTo(new[] { "b:Released:" + before }));
		}

		[Test]
		public void WithTheDoorOffTheSplitOffMakesTheSameListWritesAndNoLeaseCall()
		{
			var rig = new Rig(on: false);
			Unit a = new("a"), b = new("b");
			var source = rig.NewSquad();
			source.Units.Add(a);
			source.Units.Add(b);
			var half = new Squad(rig.Book);
			SquadMoves.SplitOff<Squad, Unit, string>(null, rig.Roster, source.Units, half, half.Units, new[] { b });

			Assert.That(rig.Calls, Is.Empty);
			Assert.That(half.Units.ConvertAll(u => u.Key), Is.EqualTo(new[] { "b" }));
			Assert.That(rig.Book.Contains("b", half.Units));
		}

		[Test]
		public void AUnitStillOutWhenTheMoveEndsIsReleasedThenAndNestedMovesEndOnce()
		{
			var rig = new TokenRig();
			Unit a = new("a"), b = new("b");
			var from = rig.NewSquad(a, b);
			var to = rig.NewSquad();
			long ta = rig.Token("a"), tb = rig.Token("b");

			using (SquadLeaseDoor<string>.Move(rig.Door))
			{
				using (SquadLeaseDoor<string>.Move(rig.Door))
				{
					from.Units.Remove(a);
					from.Units.Remove(b);
				}

				Assert.That(rig.Ended, Is.Empty, "the inner end releases nothing");
				to.Units.Add(a);
			}

			Assert.That(rig.Token("a"), Is.EqualTo(ta));
			Assert.That(rig.Ended, Is.EqualTo(new[] { "b:Released:" + tb }), "b went to no squad: released at the end of the move");
			Assert.That(rig.Claimed, Is.EquivalentTo(new[] { "a" }));

			// After the move the door is back to immediate releases.
			to.Units.Remove(a);
			Assert.That(rig.Owner("a"), Is.Null);
			Assert.That((rig.Door.Moves, rig.Door.Releases), Is.EqualTo((1, 2)));
		}

		[Test]
		public void AReleaseMadeElsewhereInsideAMoveIsFollowedByANewClaim()
		{
			var rig = new TokenRig();
			var a = new Unit("a");
			var from = rig.NewSquad(a);
			var to = rig.NewSquad();
			var before = rig.Token("a");
			using (SquadLeaseDoor<string>.Move(rig.Door))
			{
				from.Units.Remove(a);

				// An older release site (dismiss, detach) let the unit go itself.
				rig.Claimed.Remove("a");
				rig.Table.Release("a", Me);
				to.Units.Add(a);
			}

			Assert.That(rig.Owner("a"), Is.EqualTo(Me), "the door does not trust a lease it no longer holds");
			Assert.That(rig.Token("a"), Is.Not.EqualTo(before));
			Assert.That(rig.Claimed, Does.Contain("a"));
		}

		// The adapter the squad manager uses, bound to the real lease table. Resolves counts the registry lookups.
		sealed class AdapterRig
		{
			public readonly SquadMembershipBook<string, ISquadMemberContainer<string>> Book = new();
			public readonly BotLeaseTable<string> Table = new(enforceGenerations: true);
			public readonly HashSet<string> Claimed = new();
			public readonly SquadRoster<Squad> Roster = new(s => s.Units.Record(), s => s.Units.Forget());
			public readonly SquadLeaseAdapter<string, BotLeaseTable<string>> Adapter;
			public readonly List<string> Ended = new();
			public bool Open = true;
			public int Resolves;

			public AdapterRig()
			{
				Adapter = new SquadLeaseAdapter<string, BotLeaseTable<string>>(Claimed,
					() => { Resolves++; return Open ? Table : null; },
					(t, k) => t.TryClaim(k, Me, BotLeasePurpose.Squad, 100, 200),
					(t, k) => t.Release(k, Me));
				Book.Entered = Adapter.Entered;
				Book.Left = Adapter.Left;
				Table.OnEnded += e => Ended.Add(e.Key + ":" + e.Reason);
			}

			public string Owner(string key) => Table.LeaseOf(key, 100)?.Owner;

			public Squad NewSquad(params Unit[] units)
			{
				var s = new Squad(Book);
				foreach (var u in units)
					s.Units.Add(u);

				Roster.Add(s);
				return s;
			}
		}

		[Test]
		public void AnUnmatchedExitInAMoveIsReleasedThroughTheAdapterWhenTheMoveEnds()
		{
			// Sol HOLD on 39a2374c: the release at the end of a move ran after the Left call had put its registry away
			// (a stalemate participant that left its squad and failed the new squad's live/ownership checks).
			var rig = new AdapterRig();
			Unit a = new("a"), b = new("b");
			var from = rig.NewSquad(a, b);
			var to = rig.NewSquad();
			var before = rig.Resolves;

			Assert.DoesNotThrow(() =>
			{
				using (SquadLeaseDoor<string>.Move(rig.Adapter.Door))
				{
					from.Units.Remove(a);
					from.Units.Remove(b);
					to.Units.Add(a);
					Assert.That(rig.Owner("b"), Is.EqualTo(Me), "held until the move ends");
				}
			});

			Assert.That(rig.Owner("b"), Is.Null, "b entered no squad: its lease is really released at the end of the move");
			Assert.That(rig.Ended, Is.EqualTo(new[] { "b:Released" }));
			Assert.That(rig.Owner("a"), Is.EqualTo(Me));
			Assert.That(rig.Claimed, Is.EquivalentTo(new[] { "a" }));
			Assert.That(rig.Resolves - before, Is.EqualTo(4), "one lookup per list write that reaches the book, one for the release at the end");
		}

		[Test]
		public void AMoveThatEndsAfterTheRegistryWentAwayReleasesNothingAndDoesNotThrow()
		{
			var rig = new AdapterRig();
			var a = new Unit("a");
			var from = rig.NewSquad(a);
			Assert.DoesNotThrow(() =>
			{
				using (SquadLeaseDoor<string>.Move(rig.Adapter.Door))
				{
					from.Units.Remove(a);
					rig.Open = false;
				}
			});

			Assert.That(rig.Ended, Is.Empty);
			Assert.That(rig.Claimed, Is.Empty, "the manager no longer counts it as held");
		}

		[Test]
		public void WhileTheDoorIsClosedTheAdapterMakesNoRegistryCall()
		{
			var rig = new AdapterRig { Open = false };
			var a = new Unit("a");
			var s = rig.NewSquad(a);
			s.Units.Remove(a);
			Assert.That(rig.Table.Count, Is.EqualTo(0));
			Assert.That((rig.Adapter.Door.Claims, rig.Adapter.Door.Refused, rig.Adapter.Door.Releases), Is.EqualTo((0, 0, 0)));

			// Opened later (the registry's condition landed): the next write claims.
			rig.Open = true;
			s.Units.Add(a);
			Assert.That(rig.Owner("a"), Is.EqualTo(Me));
		}

		[Test]
		public void OneListWriteResolvesTheRegistryOnce()
		{
			var rig = new AdapterRig();
			var a = new Unit("a");
			var s = rig.NewSquad();
			s.Units.Add(a);
			Assert.That(rig.Resolves, Is.EqualTo(1));
			s.Units.Remove(a);
			Assert.That(rig.Resolves, Is.EqualTo(2));
			Assert.That(rig.Owner("a"), Is.Null);
		}

		// Save and load. A load is what IGameSaveTraitData.ResolveTraitData does: the roster is cleared, each saved squad
		// gets its units while it is not yet in the roster, then it is added. No lease or token is read from the save.
		[Test]
		public void ALoadIntoALiveRosterReleasesTheOldMembersAndClaimsTheRestoredOnes()
		{
			var rig = new AdapterRig();
			rig.NewSquad(new Unit("a"), new Unit("b"));
			rig.NewSquad(new Unit("c"));
			var before = rig.Table.LeaseOf("a", 100)?.Generation ?? 0;
			Assert.That(before, Is.Not.EqualTo(0));

			rig.Roster.Clear();
			Assert.That(rig.Claimed, Is.Empty, "clearing the roster leaves no squad lease behind");
			Assert.That((rig.Owner("a"), rig.Owner("b"), rig.Owner("c")), Is.EqualTo(((string)null, (string)null, (string)null)));

			// The save holds a and b in one squad; c is not in it (gone between save and load).
			rig.NewSquad(new Unit("a"), new Unit("b"));

			Assert.That(rig.Claimed, Is.EquivalentTo(new[] { "a", "b" }));
			Assert.That((rig.Owner("a"), rig.Owner("b"), rig.Owner("c")), Is.EqualTo((Me, Me, (string)null)));
			Assert.That(rig.Table.LeaseOf("a", 100)?.Generation ?? 0, Is.Not.EqualTo(before), "a lease is rebuilt on load, its old token is never reused");
			Assert.That((rig.Adapter.Door.Bypass, rig.Adapter.Door.RefusedNow), Is.EqualTo((0, 0)));
		}

		[Test]
		public void ALoadIntoAFreshWorldClaimsEachRestoredMemberOnceAndLeavesAForeignUnitAlone()
		{
			// A loaded game starts with an empty registry and an empty claimed set; another module restored first and holds x.
			var rig = new AdapterRig();
			rig.Table.TryClaim("x", "engineers", BotLeasePurpose.Squad, 100, 200);
			var shared = new Unit("b");

			var s1 = rig.NewSquad(new Unit("a"), shared, new Unit("x"));
			rig.NewSquad(shared);

			Assert.That(rig.Claimed, Is.EquivalentTo(new[] { "a", "b" }));
			Assert.That(rig.Adapter.Door.Claims, Is.EqualTo(2), "a unit saved in two squads is claimed once");
			Assert.That(rig.Owner("x"), Is.EqualTo("engineers"));
			Assert.That(s1.Units.Count, Is.EqualTo(3), "the refused unit stays in the restored list for the heartbeat to hand off");
			Assert.That(rig.Adapter.Door.RefusedNow, Is.EqualTo(1));
			Assert.That(rig.Ended, Is.Empty, "a load ends no lease in a fresh world");
		}

		[Test]
		public void ALoadBeforeTheRegistryIsThereTouchesNothingAndTheHeartbeatClaimsTheMembers()
		{
			var rig = new AdapterRig { Open = false };
			var s = rig.NewSquad(new Unit("a"), new Unit("b"));

			Assert.That(rig.Claimed, Is.Empty);
			Assert.That((rig.Owner("a"), rig.Owner("b")), Is.EqualTo(((string)null, (string)null)));
			Assert.That(s.Units.Count, Is.EqualTo(2), "the restored squad is complete without a registry");

			// The registry is there from the first bot tick on: the heartbeat claims every member, as it did before S3.
			rig.Open = true;
			foreach (var key in s.Units.Keys())
			{
				Assert.That(rig.Table.TryClaim(key, Me, BotLeasePurpose.Squad, 100, 200));
				rig.Adapter.Door.HeartbeatClaimed(key);
				rig.Claimed.Add(key);
			}

			Assert.That((rig.Owner("a"), rig.Owner("b")), Is.EqualTo((Me, Me)));

			// These two count as writes the door did not see (DEV counter only): the door was closed when they were restored.
			Assert.That(rig.Adapter.Door.Bypass, Is.EqualTo(2));

			// From here the door works as usual.
			s.Units.RemoveAt(0);
			Assert.That(rig.Owner("a"), Is.Null);
			Assert.That(rig.Claimed, Is.EquivalentTo(new[] { "b" }));
		}
	}
}
