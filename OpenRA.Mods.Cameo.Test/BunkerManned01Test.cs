#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Reflection;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.GameRules;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class BunkerManned01Test
	{
		static T With<T>(string field, object value) where T : new()
		{
			var result = new T();
			typeof(T).GetField(field, BindingFlags.Instance | BindingFlags.Public).SetValue(result, value);
			return result;
		}

		static T Fill<T>(T info, params (string Field, object Value)[] values)
		{
			foreach (var (field, value) in values)
				typeof(T).GetField(field, BindingFlags.Instance | BindingFlags.Public).SetValue(info, value);
			return info;
		}

		static AttackGarrisonedInfo Ports(params WVec[] ports) => Fill(new AttackGarrisonedInfo(), ("PortOffsets", ports));

		static ArmamentInfo Gun(string name = "primary") => Fill(new ArmamentInfo(), ("Name", name), ("Weapon", "gun"));

		// Ruleset runs the load checks of the game: every gun needs a weapon, every mobile a locomotor on the world actor.
		static Ruleset Rules(Dictionary<string, ActorInfo> actors)
		{
			actors["world"] = new ActorInfo("world", With<LocomotorInfo>("Name", "foot"));
			var weapons = new Dictionary<string, WeaponInfo> { ["gun"] = new WeaponInfo() };
			return new Ruleset(actors, weapons, null, null, null, null, null, null);
		}

		[Test]
		public void InfantryCargoBunkerIsManagedButTheTankBunkerIsUnchanged()
		{
			var bunker = new ActorInfo("bunker", new BuildingInfo(), Ports(WVec.Zero), new BotFragileInfo(),
				With<BuildableInfo>("Queue", new[] { "Building" }.ToFrozenSet()),
				With<CargoInfo>("Types", new[] { "Infantry" }.ToFrozenSet()));
			var tankBunker = new ActorInfo("tank", new BuildingInfo(), Ports(WVec.Zero),
				With<CargoInfo>("Types", new[] { "Vehicle" }.ToFrozenSet()));
			var infantry = new ActorInfo("infantry", new BuildableInfo(), With<MobileInfo>("Locomotor", "foot"),
				new WithInfantryBodyInfo(), Gun(), With<PassengerInfo>("CargoType", "Infantry"));
			var actors = new Dictionary<string, ActorInfo> { ["bunker"] = bunker, ["tank"] = tankBunker, ["infantry"] = infantry };
			var rules = Rules(actors);
			Assert.That(BotBunkerRule.IsBunker(rules, bunker), Is.True);
			Assert.That(BotBunkerRule.IsBunker(rules, tankBunker), Is.False);
			Assert.That(BotBunkerRule.PlannerFragile(rules, bunker, true), Is.False);
			Assert.That(BotBunkerRule.PlannerFragile(rules, bunker, false), Is.True, "Classic retains its classification");
			Assert.That(new GarrisonDefenseBotModuleInfo().BunkerManned01, Is.False);
		}

		[TestCase(true, false, true, false)]
		[TestCase(false, true, true, false)]
		[TestCase(false, false, false, false)]
		[TestCase(false, false, true, true)]
		public void AnotherBunkerNeedsACrewAndNoEarlierUnmannedBunker(bool queued, bool undermanned, bool crew, bool allowed)
		{
			Assert.That(BotBunkerRule.AllowsStart(queued, undermanned, crew), Is.EqualTo(allowed));
			Assert.That(BotBunkerRule.Undermanned(9, 0, false), Is.True);
			Assert.That(BotBunkerRule.Undermanned(9, 8, false), Is.False);
		}

		[TestCase(true, false, false, 0, BotBunkerRule.HeroOrder.Stay)]
		[TestCase(false, false, false, 0, BotBunkerRule.HeroOrder.Bunker)]
		[TestCase(false, false, true, 0, BotBunkerRule.HeroOrder.Home)]
		[TestCase(false, true, true, 0, BotBunkerRule.HeroOrder.Bunker)]
		[TestCase(false, true, true, 1500, BotBunkerRule.HeroOrder.Free)]
		public void HeroKeepsItsFightThenUsesItsSafeRoute(bool attacking, bool atHome, bool far, int missing, BotBunkerRule.HeroOrder action)
		{
			Assert.That(BotBunkerRule.HeroAssignment(attacking, atHome, far, missing), Is.EqualTo(action));
		}

		[Test]
		public void AThreatenedBunkerKeepsItsApproachOpenAtHigherCost()
		{
			Assert.That(BotBunkerRule.ApproachCost(900, 36), Is.EqualTo(900));
			Assert.That(BotBunkerRule.ApproachCost(900, 49), Is.EqualTo(int.MaxValue));
		}

		[TestCase("tkm_bunker", 4)]
		[TestCase("naxis_naxibunker", 6)]
		public void MountedOwnGunBunkerTakesCrewButNeverOwnsTheCrewStartGate(string name, int capacity)
		{
			var root = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
			while (root != null && !File.Exists(Path.Combine(root.FullName, "mods/cameo/mod.yaml")))
				root = root.Parent;

			Assert.That(root, Is.Not.Null);
			var raw = MiniYamlMirrorRuleset.FromRepo(root.FullName).Resolve(name);
			Assert.That(raw.ChildrenNamed("Armament"), Is.Not.Empty);
			Assert.That(raw.Child("AttackGarrisoned"), Is.Not.Null);

			var cargo = raw.Child("Cargo");
			Assert.That(int.Parse(cargo.Child("MaxWeight").Value), Is.EqualTo(capacity));
			var types = cargo.Child("Types").Value.Split(',').Select(t => t.Trim()).ToFrozenSet();
			var names = raw.Child("AttackGarrisoned").Child("Armaments").Value.Split(',').Select(t => t.Trim());
			var ports = raw.Child("AttackGarrisoned").Child("PortOffsets");
			Assert.That(ports, Is.Not.Null);
			var arms = Ports(FieldLoader.GetValue<WVec[]>("PortOffsets", ports.Value));
			typeof(AttackBaseInfo).GetField("Armaments").SetValue(arms, System.Collections.Immutable.ImmutableArray.CreateRange(names));
			var bunker = new ActorInfo(name, new BuildingInfo(), Gun(), arms,
				With<CargoInfo>("Types", types));
			var infantry = new ActorInfo("infantry", new BuildableInfo(), With<MobileInfo>("Locomotor", "foot"),
				new WithInfantryBodyInfo(), Gun("garrisoned"), With<PassengerInfo>("CargoType", "Infantry"));
			var actors = new Dictionary<string, ActorInfo> { [name] = bunker, ["infantry"] = infantry };
			var rules = Rules(actors);

			Assert.That(BotBunkerRule.CrewSite(rules, bunker), Is.True);
			Assert.That(BotBunkerRule.Weight(bunker, infantry), Is.EqualTo(1));
			Assert.That(BotBunkerRule.IsBunker(rules, bunker), Is.False);
		}

		[Test]
		public void NewCrewRouteRejoinsTheGateAfterAnUnreachableBunkerTimedOut()
		{
			Assert.That(BotBunkerRule.RouteStillBlocksStarts(1799, 300), Is.True);
			Assert.That(BotBunkerRule.RouteStillBlocksStarts(1800, 300), Is.False);
			Assert.That(BotBunkerRule.RouteStillBlocksStarts(1900, -1), Is.True);
			Assert.That(BotBunkerRule.RouteStillBlocksStarts(5000, -1), Is.True, "no candidate tried a route");
		}

		[Test]
		public void BunkerDomainVisitsTheForwardCellsFirstAndMarksAdjacentTiles()
		{
			var search = new BunkerSiteSearchCA([new PlaceAnywhereCA.Rect(1, 0, 4, 2)], new CPos(5, 0));
			Assert.That(search.Next(), Is.EqualTo(new CPos(4, 0)));
			var halo = new HashSet<CPos>();
			BunkerSiteSearchCA.AddHalo(halo, [new CPos(12, 12), new CPos(13, 12)]);
			Assert.That(halo.Contains(new CPos(14, 12)), Is.True);
			Assert.That(halo.Contains(new CPos(15, 12)), Is.False);
			Assert.That(BunkerSiteSearchCA.AimNeedsRestart(new CPos(0, 0), new CPos(6, 0)), Is.False);
			Assert.That(BunkerSiteSearchCA.AimNeedsRestart(new CPos(0, 0), new CPos(7, 0)), Is.True);
		}

		[Test]
		public void OrdinaryPassengersCannotSpendTheReservedSeat()
		{
			Assert.That(BotBunkerRule.OrdinaryCapacity(10, 1), Is.EqualTo(9));
			Assert.That(BotBunkerRule.OrdinaryCapacity(8, 0), Is.EqualTo(8));
			Assert.That(BotBunkerRule.OrdinaryCapacity(1, 2), Is.Zero);
		}
	}
}
