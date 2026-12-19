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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	// M2-e S3 (restraint row squad_door_refused_removes): a refused lease claim takes the unit out of the squad list that took it, at the end of
	// that list's write. Pure: lists, book and door are the classes the manager uses, with plain delegates for the claim and the release.
	[TestFixture]
	public sealed class SquadDoorRefusedRemovesTest
	{
		sealed class Unit
		{
			public readonly string Key;
			public Unit(string key) { Key = key; }
		}

		sealed class Rig
		{
			public readonly SquadMembershipBook<string, ISquadMemberContainer<string>> Book = new();
			public readonly SquadMemberList<Unit, string> A = new(u => u.Key);
			public readonly SquadMemberList<Unit, string> B = new(u => u.Key);
			public readonly HashSet<string> Claimed = new();
			public readonly List<string> Released = new();
			public readonly SquadLeaseDoor<string> Door;
			public readonly List<string> Reported = new();
			public int ACountWhenReported = -1;
			public bool HeldWhenReported = true;
			public bool Grant;

			public Rig(bool removeRefused)
			{
				Door = new SquadLeaseDoor<string>(Claimed, _ => Grant, k => Released.Add(k), null, () => removeRefused);
				Book.EnteredIn = Door.Entered;
				Book.Left = Door.Left;
				Book.RefusedRemoved = k =>
				{
					Reported.Add(k);
					ACountWhenReported = A.Count;
					HeldWhenReported = Book.Contains(k, A) || Book.Contains(k, B);
				};
				A.Bind(Book);
				B.Bind(Book);
				A.Record();
				B.Record();
			}
		}

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void RefusedClaimLeavesTheListAtTheEndOfItsWrite()
		{
			var rig = new Rig(removeRefused: true);
			rig.A.Add(new Unit("a"));

			Assert.That(rig.A.Count, Is.EqualTo(0), "the refused unit is out of the list that took it");
			Assert.That(rig.Book.Count, Is.EqualTo(0), "and the book no longer holds it");
			Assert.That(rig.Door.Refused, Is.EqualTo(1));
			Assert.That(rig.Door.RefusedNow, Is.EqualTo(0), "the refusal ends with the unit's removal");
			Assert.That(rig.Released.Count, Is.EqualTo(0), "nothing was claimed, so nothing is released");
		}

		[Test]
		public void TheRemovalWaitsForTheEndOfTheWriteAndIsNeverInsideTheBookCallback()
		{
			var rig = new Rig(removeRefused: true);
			var countInsideTheCallback = -1;
			rig.Book.EnteredIn += (_, _) => countInsideTheCallback = rig.A.Count; // runs after the door, inside Note

			rig.A.Add(new Unit("a"));

			Assert.That(countInsideTheCallback, Is.EqualTo(1), "inside the callback the list still holds the unit: no removal inside Note");
			Assert.That(rig.A.Count, Is.EqualTo(0), "the removal is done when the write returns");
		}

		[Test]
		public void SwitchOffLeavesTheUnitForTheHeartbeatAsBefore()
		{
			var rig = new Rig(removeRefused: false);
			rig.A.Add(new Unit("a"));

			Assert.That(rig.A.Count, Is.EqualTo(1), "switch off: the refused unit stays in its list");
			Assert.That(rig.Book.Contains("a", rig.A), Is.True);
			Assert.That(rig.Door.RefusedNow, Is.EqualTo(1), "the heartbeat still hands it off");
		}

		[Test]
		public void AcceptedClaimKeepsTheUnit()
		{
			var rig = new Rig(removeRefused: true) { Grant = true };
			rig.A.Add(new Unit("a"));

			Assert.That(rig.A.Count, Is.EqualTo(1));
			Assert.That(rig.Door.Claims, Is.EqualTo(1));
			Assert.That(rig.Door.Refused, Is.EqualTo(0));
		}

		[Test]
		public void DoubleCaseOnlyTheRefusingContainerDropsTheUnit()
		{
			var rig = new Rig(removeRefused: true) { Grant = true };
			rig.A.Add(new Unit("a"));
			rig.B.Add(new Unit("a")); // a second container: a Double, no door call
			Assert.That(rig.Book.ContainerCount("a"), Is.EqualTo(2));

			// A is the container whose claim was refused: it asks for the unit to go, then its next write runs the removal.
			rig.A.DeferRemoval("a");
			rig.A.Add(new Unit("z"));

			Assert.That(rig.A.Count, Is.EqualTo(1), "A keeps only its new unit");
			Assert.That(rig.A[0].Key, Is.EqualTo("z"));
			Assert.That(rig.B.Count, Is.EqualTo(1), "B keeps its unit: the refusal was A's");
			Assert.That(rig.Book.Contains("a", rig.B), Is.True);
			Assert.That(rig.Book.Contains("a", rig.A), Is.False);
			Assert.That(rig.Book.ContainerCount("a"), Is.EqualTo(1));
			Assert.That(rig.Released.Count, Is.EqualTo(0), "B still holds the unit, so the lease is not released");
		}

		[Test]
		public void RefusedRemovalIsReportedOnceAfterTheWriteOutsideTheBook()
		{
			var rig = new Rig(removeRefused: true);
			rig.A.Add(new Unit("a"));

			Assert.That(rig.Reported, Is.EqualTo(new[] { "a" }), "the manager's hand-off runs once for the dropped unit");
			Assert.That(rig.ACountWhenReported, Is.EqualTo(0), "the list is already clean when the hand-off runs");
			Assert.That(rig.HeldWhenReported, Is.False, "no container holds the unit when it is reported");
		}

		[Test]
		public void ADoubleRemovalIsNotReportedBecauseAnotherContainerStillHoldsTheUnit()
		{
			var rig = new Rig(removeRefused: true) { Grant = true };
			rig.A.Add(new Unit("a"));
			rig.B.Add(new Unit("a"));

			rig.A.DeferRemoval("a");
			rig.A.Add(new Unit("z"));

			Assert.That(rig.Reported, Is.Empty, "B still holds the unit: activeUnits and the duty map keep it");
			Assert.That(rig.Book.Contains("a", rig.B), Is.True);
		}

		[Test]
		public void TheManagerBindsTheHandOffBehindTheReport()
		{
			var manager = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.cs");
			Assert.That(manager, Does.Contain("Members.RefusedRemoved = RemovedByRefusal;"), "the book reports refused removals to the manager");
			Assert.That(manager, Does.Contain("void RemovedByRefusal(Actor a)"));

			var body = manager.Substring(manager.IndexOf("void RemovedByRefusal(Actor a)", StringComparison.Ordinal), 260);
			Assert.That(body, Does.Contain("activeUnits.Remove(a);"), "FindNewUnits can re-adopt the unit once the other module releases it");
			Assert.That(body, Does.Contain("LedgerHeartbeat(\"squad_refused_removed\", a);"));
			Assert.That(body, Does.Contain("DutyMapRelease(a);"));
		}

		[Test]
		public void TheRestraintRowIsDeclaredArmedAndNamedInTheManagerAndTheSwitchFile()
		{
			var manager = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.cs");
			Assert.That(manager, Does.Contain("public readonly bool SquadDoorRefusedRemoves = false;"));
			Assert.That(manager, Does.Contain("SquadDoorRemovesRefused"));
			Assert.That(manager, Does.Contain("internal readonly SquadMembershipBook<Actor, ISquadMemberContainer<Actor>> Members = new();"));
			Assert.That(manager, Does.Contain("Members.EnteredIn = squadLeaseAdapter.Entered;"));

			var ids = RepoFile("OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/AblationIds.SquadDoorRefusedRemoves.cs");
			Assert.That(ids, Does.Contain("\"squad_door_refused_removes\""));

			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(yaml.Split("\t\tSquadDoorRefusedRemoves: true\n").Length - 1, Is.EqualTo(6), "the same six armed postures as squad_lease_membership");

			var switches = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(switches, Does.Contain("  squad_door_refused_removes: restraint"));
		}
	}
}
