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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// M2-d commit 2 (M2D_MCV_SINGLE_ISSUER_COMMIT_PLAN_01 section 2; Fable condition C2): the order gate's MCV rule, the MCV set and the K2 selector
	/// filters, all behind the registry switch McvSingleIssuer (off in code).
	/// </summary>
	[TestFixture]
	public sealed class McvSingleIssuerGateTest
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

		const string Manager = "McvExpansionManagerBotModule@0";
		const string Clause = "leases?.McvSingleIssuerOn == true && leases.IsMcvType(";
		static readonly HashSet<string> Emergency = ["SquadManagerBotModuleCA"];

		// ---- 1. the rule (pure)

		[Test]
		public void TheManagerIsAllowedAnotherModuleIsRefusedNullAndOffAreAllowed()
		{
			Assert.That(BotOrderGate<int>.McvForeignIssuer(true, true, Manager), Is.False, "the manager (instanced)");
			Assert.That(BotOrderGate<int>.McvForeignIssuer(true, true, "McvExpansionManagerBotModule"), Is.False, "the manager (bare type)");
			Assert.That(BotOrderGate<int>.McvForeignIssuer(true, true, "UnitRepairBotModule@0"), Is.True);
			Assert.That(BotOrderGate<int>.McvForeignIssuer(true, true, "ExpansionPlannerBotModule@0"), Is.True, "the planner answers the manager; it does not order the MCV");
			Assert.That(BotOrderGate<int>.McvForeignIssuer(true, true, "SquadManagerBotModuleCA@2"), Is.True);
			Assert.That(BotOrderGate<int>.McvForeignIssuer(true, true, null), Is.False, "no issuer: allowed and counted, never refused blind");
			Assert.That(BotOrderGate<int>.McvForeignIssuer(false, true, "UnitRepairBotModule@0"), Is.False, "switch off");
			Assert.That(BotOrderGate<int>.McvForeignIssuer(true, false, "UnitRepairBotModule@0"), Is.False, "not an MCV");
		}

		[Test]
		public void AnEmergencyIsStillRefusedAndCountedOnce()
		{
			// Without the MCV rule a listed module in an emergency takes the unit over.
			Assert.That(BotOrderGate<int>.Decide("SquadManagerBotModuleCA@0", Manager, true, true, Emergency), Is.EqualTo(BotOrderVerdict.Preempt));

			var gate = new BotOrderGate<int>();
			Assert.That(gate.Judge("SquadManagerBotModuleCA@0", Manager, true, true, Emergency, false, true, true), Is.EqualTo((BotOrderVerdict.Refuse, true)));
			Assert.That(gate.McvForeignRefused, Is.EqualTo(1));
			Assert.That(gate.Preempted, Is.EqualTo(0));
			Assert.That(gate.Refused, Is.EqualTo(1));

			// The switch is its own enforcement: watch mode (EnforceAtOrderGate false) still refuses, and an unleased MCV too.
			Assert.That(gate.Judge("UnitRepairBotModule@0", null, false, false, Emergency, false, true, true).Verdict, Is.EqualTo(BotOrderVerdict.Refuse));
			Assert.That(gate.McvForeignRefused, Is.EqualTo(2));

			// The manager's own order on its leased MCV goes to the ordinary verdict.
			Assert.That(gate.Judge(Manager, "McvExpansionManagerBotModule", true, false, Emergency, false, true, true).Verdict, Is.EqualTo(BotOrderVerdict.Allow));
			Assert.That(gate.McvForeignRefused, Is.EqualTo(2));
		}

		[Test]
		public void ANullIssuerOnAnArmedMcvIsAllowedAndCountedAsUnattributed()
		{
			var gate = new BotOrderGate<int>();
			Assert.That(gate.Judge(null, null, true, false, Emergency, false, true, true).Verdict, Is.EqualTo(BotOrderVerdict.Allow));
			Assert.That(gate.McvUnattributed, Is.EqualTo(1));
			Assert.That(gate.Unattributed, Is.EqualTo(1));

			gate.Judge(null, null, true, false, Emergency, false, false, true);
			gate.Judge(null, null, true, false, Emergency, false, true, false);
			Assert.That(gate.McvUnattributed, Is.EqualTo(1), "off, or not an MCV: not an MCV count");
			Assert.That(gate.Unattributed, Is.EqualTo(3));
			Assert.That(gate.McvForeignRefused, Is.EqualTo(0));
		}

		[Test]
		public void TheSwitchOffJudgeIsTheOldJudge()
		{
			var gate = new BotOrderGate<int>();
			Assert.That(gate.Judge("UnitRepairBotModule@0", null, true, false, Emergency), Is.EqualTo((BotOrderVerdict.Allow, false)));
			Assert.That(gate.Judge("SquadManagerBotModuleCA@0", Manager, true, true, Emergency), Is.EqualTo((BotOrderVerdict.Preempt, true)));
			Assert.That(gate.McvForeignRefused + gate.McvUnattributed, Is.EqualTo(0));
		}

		// ---- 2. pins

		[Test]
		public void TheGateJudgesTheMcvRuleBeforeDecideAndRecordsItTheSameWay()
		{
			var bot = Source("mods/Cameo/Traits/ModularBot.cs");
			var evaluate = Section(bot, "GatePlan GateEvaluate(", "bool GateHoldersUnchanged(");
			var rule = evaluate.IndexOf("BotModules.BotOrderGate<Actor>.McvForeignIssuer(mcvArmed, mcv, issuer)", StringComparison.Ordinal);
			var decide = evaluate.IndexOf("BotModules.BotOrderGate<Actor>.Decide(", StringComparison.Ordinal);
			Assert.That(rule, Is.GreaterThan(evaluate.IndexOf("((IBotUnitLeases)registry).LeaseOf(unit)", StringComparison.Ordinal)));
			Assert.That(rule, Is.LessThan(decide), "the MCV rule precedes the lease verdict, so an emergency cannot preempt past it");
			Assert.That(evaluate, Does.Contain("var mcv = mcvArmed && registry.IsMcvType(unit.Info);"), "the set is read only while the switch is on");
			Assert.That(evaluate, Does.Contain("BotModules.BotOrderVerdict.Refuse, lease?.Revision ?? 0) { Mcv = true });\n\t\t\t\t\treturn false;"));

			var record = Section(bot, "void GateRecord(GatePlan plan)", "void RecordLeaseConflict(");
			Assert.That(Count(record, "gate.Judge("), Is.EqualTo(1));
			Assert.That(record, Does.Contain("registry.IsMigratedLane(plan.Issuer), mcvArmed, m.Mcv, m.TransportRefused);"));

			// Condition C2: the DEV lines name the issuer, the order string and the unit; DEV builds only.
			var refused = record.IndexOf("ORDERGATE MCV refused {plan.Issuer} {m.Order.OrderString} {m.Unit.Info.Name} {m.Unit.ActorID}", StringComparison.Ordinal);
			var unattributed = record.IndexOf("ORDERGATE MCV unattributed {m.Order.OrderString} {m.Unit.Info.Name} {m.Unit.ActorID}", StringComparison.Ordinal);
			Assert.That(refused, Is.GreaterThan(0));
			Assert.That(unattributed, Is.GreaterThan(refused));
			Assert.That(record.LastIndexOf("#if CAMEO_DEV_LOGGING", refused, StringComparison.Ordinal), Is.GreaterThan(record.IndexOf("gate.Judge(", StringComparison.Ordinal)));
			Assert.That(record.IndexOf("#endif", unattributed, StringComparison.Ordinal), Is.GreaterThan(unattributed));
			Assert.That(record.IndexOf("#endif", refused, StringComparison.Ordinal), Is.GreaterThan(unattributed), "both lines sit in one DEV block");

			var gate = Source("mods/Cameo/Traits/BotModules/BotOrderGate.cs");
			Assert.That(gate, Does.Contain("public static bool McvForeignIssuer(bool armed, bool subjectIsMcv, string issuer) =>\n\t\t\tarmed && subjectIsMcv && issuer != null && BotIssuer.TypeOf(issuer) != ExpansionMcvLease.IssuerOwner;"));
		}

		[Test]
		public void OneClausePerK2ModuleInsideItsSelector()
		{
			var repair = Source("mods/Cameo/Traits/BotModules/UnitRepairBotModule.cs");
			Assert.That(Count(repair, Clause), Is.EqualTo(1));
			var loop = Section(repair, "foreach (var actor in repairCandidates.OrderBy(a => a.ActorID))", "TryAssignMobileRepair(bot, actor, leases)");
			Assert.That(loop, Does.Contain("if (leases?.McvSingleIssuerOn == true && leases.IsMcvType(actor.Info))\n\t\t\t\t\tcontinue;"));

			var beacon = Source("mods/Cameo/Traits/BotModules/BeaconResponderBotModule.cs");
			Assert.That(Count(beacon, Clause), Is.EqualTo(1));
			var combat = Section(beacon, "void CombatResponse(IBot bot, CPos cell, int threat)", ".Take(Info.MaxResponseUnits)");
			Assert.That(combat, Does.Contain("&& !(leases?.McvSingleIssuerOn == true && leases.IsMcvType(u.Actor.Info)))"));

			var look = Source("mods/Cameo/Traits/BotModules/ScoutBotModule.LookUnit.cs");
			Assert.That(Count(look, Clause), Is.EqualTo(1));
			var eligible = Section(look, "bool LookEligible(Actor actor, IBotUnitLeases leases)", "return ScoutLookUnit.Eligible(");
			Assert.That(eligible, Does.Contain("if (leases?.McvSingleIssuerOn == true && leases.IsMcvType(actor.Info))\n\t\t\t\treturn false;"));

			// Pin only (an explicit type list keeps MCVs out): the cargo loader's passenger list.
			Assert.That(Source("mods/Cameo/Traits/BotModules/LoadCargoBotModuleAS.cs"), Does.Contain("passengerTypes.Contains(at.Actor.Info.Name)"));
		}

		[Test]
		public void TheSwitchIsOffInCodeAndTheSetComesFromTheManagersList()
		{
			var registry = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			Assert.That(registry, Does.Contain("public readonly bool McvSingleIssuer = false;"));
			Assert.That(registry, Does.Contain("public bool McvSingleIssuerOn => Info.McvSingleIssuer;"));
			Assert.That(Count(registry, "TraitsImplementing<McvExpansionManagerBotModule>()"), Is.EqualTo(1), "one source: the manager's own McvTypes");
			Assert.That(registry, Does.Contain("if (mcvTypes == null)\n\t\t\t{\n\t\t\t\tmcvTypes = [];"), "filled once, at first use");
			Assert.That(registry, Does.Contain("mcvTypes.UnionWith(manager.Info.McvTypes);"));

			var contract = Source("mods/CA/Traits/BotModules/IBotUnitLeases.cs");
			Assert.That(contract, Does.Contain("bool McvSingleIssuerOn => false;"), "no registry = off");
			Assert.That(contract, Does.Contain("bool IsMcvType(ActorInfo info) => false;"));

			// M2-d arming (USER "arm all, USER tests"): one yaml line, in the one registry block (genericbot), off in code.
			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml.Split("\t\tMcvSingleIssuer: true\n").Length - 1, Is.EqualTo(1), "armed once");
			var block = yaml.Substring(yaml.IndexOf("\tBotUnitLeaseRegistry:\n", StringComparison.Ordinal));
			block = block.Substring(0, block.IndexOf("\t\tRequiresCondition: genericbot\n", StringComparison.Ordinal));
			Assert.That(block, Does.Contain("\t\tMcvSingleIssuer: true\n"), "in the genericbot registry block");
		}

		// ---- 3. the selector scan

		// Every bot module file that selects actors by trait (ActorsHavingTrait<) and queues orders (QueueOrder() is listed here with the text that keeps
		// MCVs out of its unit selection: the IsMcvType clause, or an explicit trait or type list (or it selects buildings, enemies or counts only).
		// A new file with both tokens fails until it is classified here.
		static readonly Dictionary<string, string> Selectors = new()
		{
			["Cameo/Traits/BotModules/BotSituation.cs"] = "player.World.ActorsHavingTrait<Production>()", // production buildings
			["Cameo/Traits/BotModules/BridgeRepairBotModule.cs"] = "world.ActorsHavingTrait<RepairsBridges>()",
			["Cameo/Traits/BotModules/CratePickupBotModule.cs"] = "Info.IncludedUnitTypes.Contains(a.Info.Name)", // type lists (pin only)
			["Cameo/Traits/BotModules/DeployBotModule.cs"] = "world.ActorsHavingTrait<GrantConditionOnDeploy>()",
			["Cameo/Traits/BotModules/EngineerBotModule.cs"] = "world.ActorsHavingTrait<Captures>()",
			["Cameo/Traits/BotModules/ExpansionPlannerBotModule.McvSafe.cs"] = "void McvSafeIssue(Actor mcv", // the planner: its MCV orders are off while the switch is on (commit 3a, McvSingleIssuerPlannerTest)
			["Cameo/Traits/BotModules/ExpansionPlannerBotModule.SlaveMinerField01.cs"] = "miner.Info.TraitInfos<BuildingInfo>().FirstOrDefault() is not { } here)\n\t\t\t\t\tcontinue;", // own deployed ore refineries, buildings only (SLAVE-MINER-FIELD-01)
			["Cameo/Traits/BotModules/GarrisonContestBotModule.cs"] = "world.ActorsHavingTrait<Garrisoner>()",
			["Cameo/Traits/BotModules/GarrisonDefenseBotModule.cs"] = "CanFightFromGarrison(a)",
			["Cameo/Traits/BotModules/GarrisonDefenseBotModule.BunkerManned01.cs"] = ".Where(p => p.Weight > 0 && (p.Hero ?", // BUNKER-MANNED-01: crew = a unit with an infantry body and a bunker armament (BotBunkerRule.Weight, pinned below); the Unload order goes to the bunker
			["Cameo/Traits/BotModules/PlugSpawnerBotModuleCA.cs"] = "world.ActorsHavingTrait<Pluggable>()",
			["Cameo/Traits/BotModules/SupportPowerSliceBotModule.cs"] = "world.ActorsHavingTrait<IOccupySpace>().Where(x => Legal(x, decision))", // power targets
			["Cameo/Traits/BotModules/UnitRepairBotModule.cs"] = Clause,
			["CA/Traits/BotModules/BaseBuilderBotModuleCA.cs"] = "world.ActorsHavingTrait<Refinery>()", // buildings
			["CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs"] = "world.ActorsHavingTrait<BaseProvider>()", // buildings and enemy units
			["CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.BunkerSites01.cs"] = "&& actor.Info.TraitInfoOrDefault<BuildingInfo>() is { } building)", // BUNKER-MANNED-01: own bunkers (buildings) and armed actors, read for spacing and range; the one order is a CancelProduction of a queue item
			["CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.RefineryReady.cs"] = "world.ActorsHavingTrait<BaseProvider>().Count(a => a.Owner == player)", // counts only (PROTOSS-STALL-FIX-01): the one order is a CancelProduction of a queue item, no unit selection
			["CA/Traits/BotModules/CaptureManagerBotModuleCA.cs"] = "world.ActorsHavingTrait<Captures>()",
			["CA/Traits/BotModules/HarvesterBotModuleCA.cs"] = "world.ActorsHavingTrait<Harvester>()",
			["CA/Traits/BotModules/HarvesterBotModuleCA.HarvHitFarGuard01.cs"] = "a.Info.HasTraitInfo<BuildingInfo>())", // own armed buildings, read as cover points; orders go to harvesters
			["CA/Traits/BotModules/SquadManagerBotModuleCA.AggTeam.cs"] = "World.ActorsHavingTrait<BaseBuilding>()", // buildings
			["CA/Traits/BotModules/SquadManagerBotModuleCA.cs"] = "!Info.ExcludeFromSquadsTypes.Contains(a.Info.Name)", // type list (pin only)
			["CA/Traits/BotModules/SquadManagerBotModuleCA.Stalemate.cs"] = "World.ActorsHavingTrait<AttackBase>()", // armed units (pin only)
			["CA/Traits/BotModules/SquadManagerBotModuleCA.TeamLead.cs"] = "World.ActorsHavingTrait<BaseBuilding>()", // buildings
			["CA/Traits/BotModules/Squads/States/GroundStatesCA.cs"] = "owner.World.ActorsHavingTrait<Building>()", // targets
			["CA/Traits/BotModules/Squads/States/NavyStatesCA.cs"] = "owner.World.ActorsHavingTrait<Building>()", // targets
			["CA/Traits/BotModules/Squads/States/StateBaseCA.cs"] = "squad.World.ActorsHavingTrait<Building>()", // targets
			["CA/Traits/BotModules/UnitBuilderBotModuleCA.cs"] = "world.ActorsHavingTrait<Transforms>().Count(", // counts only
			["CA/Traits/BotModules/UnitBuilderBotModuleCA.HarvesterTarget.cs"] = "h.HarvesterTypes.Contains(a.Info.Name)", // counts only
		};

		[Test]
		public void EveryTraitSelectorThatQueuesOrdersIsClassified()
		{
			var root = Path.Combine(AppContext.BaseDirectory, "source", "mods");
			var found = new List<string>();
			foreach (var dir in new[] { "Cameo/Traits/BotModules", "CA/Traits/BotModules" })
			{
				foreach (var path in Directory.GetFiles(Path.Combine(root, dir), "*.cs", SearchOption.AllDirectories))
				{
					var text = File.ReadAllText(path);
					if (text.Contains("ActorsHavingTrait<", StringComparison.Ordinal) && text.Contains("QueueOrder(", StringComparison.Ordinal))
						found.Add(Path.GetRelativePath(root, path).Replace('\\', '/'));
				}
			}

			Assert.That(found.Where(f => !Selectors.ContainsKey(f)), Is.Empty, "a new trait selector that queues orders: add the IsMcvType clause or name its type list here");
			foreach (var (file, marker) in Selectors)
				Assert.That(Source("mods/" + file), Does.Contain(marker), file);

			// BUNKER-MANNED-01: the crew weight is 0 for anything without an infantry body, so a vehicle (an MCV) is never a bunker crew candidate.
			Assert.That(Source("mods/CA/Traits/BotModules/BotBunkerSeatInfo.cs"), Does.Contain("if (!infantry.HasTraitInfo<WithInfantryBodyInfo>() || !infantry.HasTraitInfo<MobileInfo>()"));
		}
	}
}
