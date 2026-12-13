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
using System.Linq;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// WIRE-FIX-01 (audit BOT_WIRING_AUDIT_20261209_01 4b7e17bf; Leader GO 12-09): small wiring faults found by the provider/consumer and single-owner audit.
	// The modules need a world, so each fix is pinned at its site; the lease rules they call are tested in the lease table and seam tests.
	[TestFixture]
	public sealed class WireFix01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string needle) => text.Split(needle).Length - 1;

		static string Section(string text, string from, string to)
		{
			var a = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), from);
			var b = text.IndexOf(to, a + from.Length, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), to);
			return text.Substring(a, b - a);
		}

		[Test]
		public void A2TheCapturerListNamesTheTwoTiberianSunEngineersTheFactionsBuild()
		{
			// tsengineer is the template; the buildable actors are ts_gdi_engineer and forgotten_engineer, and the engineer module reads this list.
			var line = Source("packaging/ai.yaml").Split('\n').Single(l => l.TrimStart().StartsWith("CapturingActorTypes:", StringComparison.Ordinal));
			var names = line.Split(':')[1].Split(',').Select(n => n.Trim()).ToArray();
			foreach (var engineer in new[] { "ts_gdi_engineer", "forgotten_engineer", "ts_nod_engineer", "cabal_engineer" })
				Assert.That(names, Does.Contain(engineer));
			Assert.That(names.Distinct().Count(), Is.EqualTo(names.Length), "no name twice");
		}

		[Test]
		public void A3TheAirThreatListNamesTheOrcDragonActor()
		{
			var ai = Source("packaging/ai.yaml");
			Assert.That(ai, Does.Not.Contain("wc2_orc_dragon"), "the doubled, misspelt name is gone (wc2_orc_dragonwc2_orc_dragon matched no actor)");
			var lists = ai.Split('\n').Where(l => l.TrimStart().StartsWith("AirThreatUnits:", StringComparison.Ordinal)).ToArray();
			Assert.That(lists.Length, Is.EqualTo(2));
			foreach (var l in lists)
				Assert.That(l.Split(':')[1].Split(',').Select(n => n.Trim()), Does.Contain("wc2_orcs_dragon"));
		}

		[Test]
		public void A4TheBeaconSupportResponderFiltersAndClaimsLikeTheCombatResponse()
		{
			var text = Source("mods/Cameo/Traits/BotModules/BeaconResponderBotModule.cs");
			var support = Section(text, "void SupportResponse(IBot bot, CPos cell)", "CAAIUtils.BotDebug(\"AI ({0}): beacon support response");
			Assert.That(support, Does.Contain("&& !BotUnitLeases.IsClaimedByOther(leases, u.Actor, LeaseOwner)"), "a unit another module holds is not a candidate");

			var claim = support.IndexOf("!BotUnitLeases.TryClaim(leases, support.Actor, LeaseOwner, BotLeasePurpose.Beacon, ResponderLeaseTicks, out var supportToken))\n\t\t\t\treturn;", StringComparison.Ordinal);
			var pool = support.IndexOf("idlePool.Remove(support);", StringComparison.Ordinal);
			var order = support.IndexOf("bot.QueueOrder(new Order(\"Move\", support.Actor", StringComparison.Ordinal);
			Assert.That(claim, Is.GreaterThan(0), "the pick is claimed, and a refused claim takes nothing");
			Assert.That(claim, Is.LessThan(pool), "claimed before it leaves the squad pool");
			Assert.That(pool, Is.LessThan(order), "and before it is ordered");

			// Both response paths now test the lease; nothing else in the module takes a unit from the pool.
			Assert.That(Count(text, "idlePool.Remove("), Is.EqualTo(2));
			Assert.That(Count(text, "!BotUnitLeases.IsClaimedByOther(leases, u.Actor, LeaseOwner)"), Is.EqualTo(2));
		}

		[Test]
		public void A5ACargoLoaderSkipsAUnitAnyLoaderInstanceIsAlreadyWalking()
		{
			var text = Source("mods/Cameo/Traits/BotModules/LoadCargoBotModuleAS.cs");

			// The fault: three instances (Infantry, TankBunker, Battery), one owner name, so the lease filter passes a sibling's passenger.
			Assert.That(text, Does.Contain("const string LeaseOwner = nameof(LoadCargoBotModuleAS);"));
			Assert.That(Count(Source("packaging/ai.yaml"), "\tLoadCargoBotModuleAS@"), Is.GreaterThan(1), "more than one instance is mounted");

			Assert.That(text, Does.Contain("&& !BotUnitLeases.IsClaimedByOther(leases, at.Actor, LeaseOwner)\n\t\t\t\t&& !HeldByALoader(at.Actor)\n"));
			var held = Section(text, "bool HeldByALoader(Actor a)", "int LeaseHeartbeatTicks()");
			Assert.That(held, Does.Contain("loaders ??= player.PlayerActor.TraitsImplementing<LoadCargoBotModuleAS>().ToArray();"), "every instance on the player, this one included");
			Assert.That(held, Does.Contain("if (!l.IsTraitDisabled && l.Holds(a))"), "a disabled instance has released its passengers");

			// Resolved at use: the sibling traits do not exist yet in the constructor.
			var ctor = Section(text, "public LoadCargoBotModuleAS(Actor self, LoadCargoBotModuleASInfo info)", "protected override void TraitEnabled");
			Assert.That(ctor, Does.Not.Contain("loaders"));
		}

		[Test]
		public void A9AnEngineerThatLeftTheWorldLosesItsLeaseWithItsJob()
		{
			var text = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");
			var gone = Section(text, "case EngineerCheck.Gone:", "case EngineerCheck.Done:");
			var remove = gone.IndexOf("assigned.Remove(a);", StringComparison.Ordinal);
			var end = gone.IndexOf("BotMissionLease.EndHeld(leases, a, LeaseOwner);", StringComparison.Ordinal);
			Assert.That(remove, Is.GreaterThanOrEqualTo(0));
			Assert.That(end, Is.GreaterThan(remove), "the record and the lease end in the same step");
			Assert.That(end, Is.LessThan(gone.IndexOf("EndMission(a, job, check);", StringComparison.Ordinal)));
		}
	}
}
