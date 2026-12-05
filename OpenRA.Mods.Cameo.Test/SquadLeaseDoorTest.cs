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
using OpenRA.Mods.CA.Traits.BotModules.Squads;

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

		sealed class Squad
		{
			public readonly SquadMemberList<Unit, string> Units = new(u => u.Key);
			public Squad(SquadMembershipBook<string, object> book) { Units.Bind(book); }
		}

		sealed class Rig
		{
			public readonly SquadMembershipBook<string, object> Book = new();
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
			var book = new SquadMembershipBook<string, object>();
			var log = new List<string>();
			book.Entered = k => log.Add("+" + k);
			book.Left = k => log.Add("-" + k);
			object a = new(), b = new();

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
			Assert.That(rig.Door.CountersDetail(), Is.EqualTo("door_claims=1;door_refused=2;door_releases=0;door_late=1;door_bypass=2;door_refused_now=0"));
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
	}
}
