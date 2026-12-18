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
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// AIR-SCOUT-01 (USER 12-14): helicopters scout the enemy base, fog-honest, and never sit idle before or after the scout.
	// Source pins: the scout state reads only the bot's own shroud and the enemy buildings it can see; only the Gunship doctrine
	// enters it (bombers never do); no hidden enemy is read.
	[TestFixture]
	public sealed class AirScout01Test
	{
		const string Scout = "mods/CA/Traits/BotModules/Squads/States/AirScoutStatesCA.cs";
		const string Doctrine = "mods/CA/Traits/BotModules/Squads/States/AirDoctrineStatesCA.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string needle) => text.Split(needle).Length - 1;

		[Test]
		public void TheScoutStateIsFogHonest()
		{
			var src = Source(Scout);

			Assert.That(src, Does.Contain("class AirScoutStateCA : AirStateBaseCA, IState"));
			Assert.That(src, Does.Contain("shroud.IsExplored(new CPos(c.X + dx, c.Y + dy))"), "the frontier is the bot's own explored knowledge");
			Assert.That(src, Does.Contain("owner.SquadManager.IsNotHiddenUnit(a)"), "only enemy buildings visible now steer the aim");
			Assert.That(src, Does.Contain("owner.SquadManager.Player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy"));
			Assert.That(src, Does.Not.Contain("Cargo"), "occupants are never read");
		}

		[Test]
		public void TheScoutNeverGoesIdleItPicksAnAimOrHandsOver()
		{
			var src = Source(Scout);

			Assert.That(src, Does.Contain("if (aim == null || owner.Units.All("), "an aim is picked whenever none is held");
			Assert.That(src, Does.Contain("grid.Random(owner.Random)"), "with no frontier left the squad still takes a strike-grid cell");
			Assert.That(src, Does.Contain("!a.Actor.IsDead && a.Actor.CurrentActivity == null"), "a unit that stopped short is sent again");
		}

		[Test]
		public void OnlyTheGunshipDoctrineEntersTheScoutAndBombersNever()
		{
			var doc = Source(Doctrine);

			Assert.That(Count(doc, "new AirScoutStateCA(), true);"), Is.EqualTo(1), "one entry, from the Gunship idle path");

			var gunship = doc.IndexOf("class GunshipCASStateCA", StringComparison.Ordinal);
			var entry = doc.IndexOf("new AirScoutStateCA(), true);", StringComparison.Ordinal);
			var bomber = doc.IndexOf("class BomberIdleStateCA", StringComparison.Ordinal);
			Assert.That(gunship, Is.GreaterThan(0));
			Assert.That(entry, Is.GreaterThan(gunship), "the entry is inside the Gunship state");
			Assert.That(bomber, Is.GreaterThan(entry), "and before the Bomber state, which never enters the scout");
			Assert.That(doc.Substring(bomber), Does.Not.Contain("AirScoutStateCA"));
		}

		// Orchestrator fix-forward (threat map everywhere, garrisons count as AA): an aim never sits on remembered threat or visible AA,
		// and its path is threat-routed or a clean direct line.
		[Test]
		public void TheAimAndItsPathRespectTheThreatMap()
		{
			var src = Source(Scout);

			Assert.That(src, Does.Contain("owner.SquadManager.RememberedThreatAt(c) == 0"), "frontier cells with remembered threat are vetoed");
			Assert.That(src, Does.Contain("if (!NearToPosSafely(owner, map.CenterOfCell(cell)))"), "visible AA vetoes the aim");
			Assert.That(src, Does.Contain("owner.SquadManager.RouteAroundThreat(leader, cell)"), "the path is threat-routed");
			Assert.That(src, Does.Contain("return IsPathSafe(owner, leader.CenterPosition, map.CenterOfCell(cell));"), "or the direct line is clean");
			Assert.That(src, Does.Contain("owner.Bot.QueueOrder(new Order(\"Move\", a.Actor, Target.FromCell(owner.World, path[i]), i != 0));"), "orders follow the path");
		}

		[Test]
		public void TheScoutIsNotATypeListAndTheRolesComeFromTheTraits()
		{
			var src = Source(Scout);

			Assert.That(src, Does.Not.Contain("\"heli"), "the helicopter role is the trait-derived Gunship type, not a name list");
			Assert.That(src, Does.Not.Contain("\"Heli"));
		}
	}
}
