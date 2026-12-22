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
	// enters it, behind the air_scout switch (bombers never do); no hidden enemy is read; no per-tick map scan.
	[TestFixture]
	public sealed class AirScout01Test
	{
		const string Scout = "mods/CA/Traits/BotModules/Squads/States/AirScoutStatesCA.cs";
		const string Doctrine = "mods/CA/Traits/BotModules/Squads/States/AirDoctrineStatesCA.cs";
		const string Part = "mods/CA/Traits/BotModules/SquadManagerBotModuleCA.AirScoutThreat.cs";
		const string InfoPart = "mods/CA/Traits/BotModules/SquadManagerBotModuleCAInfo.AirScout.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static int Count(string text, string needle) => text.Split(needle).Length - 1;

		[Test]
		public void TheScoutStateIsFogHonest()
		{
			var src = Source(Scout);

			Assert.That(src, Does.Contain("class AirScoutStateCA : AirStateBaseCA, IState"));
			Assert.That(src, Does.Contain("shroud.IsExplored(new CPos(c.X + dx, c.Y + dy))"), "the frontier is the bot's own explored knowledge");
			Assert.That(src, Does.Contain("owner.SquadManager.IsNotHiddenUnit(a)"), "only enemy buildings visible now steer the aim");
			Assert.That(src, Does.Contain("owner.SquadManager.Player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy"), "only enemy buildings steer the aim");
			Assert.That(src, Does.Not.Contain("Cargo"), "occupants are never read");
		}

		[Test]
		public void TheStartCellsAreTheExistingPublicStartInference()
		{
			var part = Source(Part);
			var src = Source(Scout);

			Assert.That(part, Does.Contain("internal List<CPos> PublicStartCells() => InfantryRushStarts();"), "the existing public-start inference, no new helper");
			Assert.That(src, Does.Contain("owner.SquadManager.PublicStartCells()"), "the scout's first aim reads it");
			Assert.That(src, Does.Contain("if (Usable(s) && (!chosen.HasValue"), "an unexplored start is the first priority");
		}

		[Test]
		public void TheAimIsExploredOnceSeenWithALearnedTimeExit()
		{
			var src = Source(Scout);
			var part = Source(Part);

			Assert.That(src, Does.Contain("var explored = owner.SquadManager.Player.Shroud.IsExplored(aim.Value);"), "explored once seen");
			Assert.That(src, Does.Contain("var timedOut = now - aimTick >= owner.SquadManager.ScoutAimTicks;"), "the learned time exit ends an aim");
			Assert.That(src, Does.Contain("abandoned = aim;"), "the aim just left is skipped");
			Assert.That(part, Does.Contain("public const string ScoutAimTicksKnob = \"air.scout_aim_ticks\";"), "rank 351 knob");
			Assert.That(part, Does.Contain("RefineryLearn.Resolve(scoutAimKnobs, ScoutAimTicksKnob, Info.ScoutAimTicks, 300, 3000)"));
		}

		[Test]
		public void TheScoutNeverGoesIdleItPicksAnAimOrGoesHome()
		{
			var src = Source(Scout);

			Assert.That(src, Does.Contain("if (!PickAim(owner))"), "no aim is a handled case, not an idle one");
			Assert.That(src, Does.Contain("nextPickTick = now + NoAimRetryTicks;"), "a hold before the next try");
			Assert.That(src, Does.Contain("Retreat(owner, flee: false, rearm: true, repair: true);"), "no safe aim: the squad goes home once");
			Assert.That(src, Does.Contain("grid[BotRng.For(owner.Bot, nameof(AirScoutStateCA)).Next(0, grid.Length)]"), "with no frontier left the squad still takes a strike-grid cell");
			Assert.That(src, Does.Contain("a.Actor.CurrentActivity != null"), "a unit that stopped short is sent again");
			Assert.That(src, Does.Contain("if (now - lastIssueTick >= ReissueTicks)"), "the re-issue is throttled");
		}

		[Test]
		public void OnlyTheGunshipDoctrineEntersTheScoutBehindTheSwitchAndBombersNever()
		{
			var doc = Source(Doctrine);

			Assert.That(Count(doc, "new AirScoutStateCA(), true);"), Is.EqualTo(1), "one entry, from the Gunship idle path");

			var gunship = doc.IndexOf("class GunshipCASStateCA", StringComparison.Ordinal);
			var gate = doc.IndexOf("if (owner.SquadManager.AirScoutOn)", StringComparison.Ordinal);
			var entry = doc.IndexOf("new AirScoutStateCA(), true);", StringComparison.Ordinal);
			var bomber = doc.IndexOf("class BomberIdleStateCA", StringComparison.Ordinal);
			Assert.That(gunship, Is.GreaterThan(0));
			Assert.That(gate, Is.GreaterThan(gunship), "the switch gate is inside the Gunship state");
			Assert.That(entry, Is.GreaterThan(gate), "the entry is behind the switch gate");
			Assert.That(bomber, Is.GreaterThan(entry), "and before the Bomber state, which never enters the scout");
			Assert.That(doc.Substring(bomber), Does.Not.Contain("AirScoutStateCA"));
		}

		[Test]
		public void TheScoutSwitchIsArmedInEverySixGenericBlock()
		{
			var ai = Fixture("mcv_deploy_ai.yaml");

			Assert.That(Count(ai, "AirScoutOn: true"), Is.EqualTo(6), "the air_scout row arms the six generic personality blocks");
		}

		// Orchestrator fix-forward (threat map everywhere, garrisons count as AA): an aim never sits on remembered threat or visible AA,
		// and its path is threat-routed or a clean direct line.
		[Test]
		public void TheAimAndItsPathRespectTheThreatMap()
		{
			var src = Source(Scout);

			Assert.That(src, Does.Contain("owner.SquadManager.RememberedThreatAt(c) == 0"), "frontier cells with remembered threat are vetoed");
			Assert.That(src, Does.Contain("if (!NearToPosSafely(owner, map.CenterOfCell(cell)))"), "visible AA vetoes the aim");
			Assert.That(src, Does.Contain("owner.SquadManager.RouteAroundThreat(leader, chosen.Value)"), "the path is threat-routed");
			Assert.That(src, Does.Contain("return IsPathSafe(owner, leader.CenterPosition, map.CenterOfCell(cell));"), "or the direct line is clean");
			Assert.That(src, Does.Contain("SquadOrderDoor.Issue(owner.Bot, new Order(\"Move\", a.Actor, Target.FromCell(owner.World, path[i]), i != 0));"), "orders follow the path");
		}

		[Test]
		public void TheScoutDoesNotScanTheMapEveryTick()
		{
			var src = Source(Scout);

			Assert.That(src, Does.Not.Contain("FindSafePlace"), "no strike-grid safe-place scan per tick");
			Assert.That(src, Does.Not.Contain("FindDefenselessTarget"), "the defenceless fallback (a grid scan) is not the scout's target source");
			Assert.That(src, Does.Contain("frontierCache ??= BuildFrontier(owner);"), "the frontier is cached");
			Assert.That(Count(src, "BuildFrontier(owner)"), Is.EqualTo(2), "the cache fill and the empty-cache rebuild");
		}

		[Test]
		public void TheSwitchInfoIsOffByDefaultWithTheLearnedPrior()
		{
			var info = Source(InfoPart);

			Assert.That(info, Does.Contain("public readonly bool AirScoutOn = false;"), "the switch row's flag is off until armed in ai.yaml");
			Assert.That(info, Does.Contain("public readonly int ScoutAimTicks = 900;"), "the design prior");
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
