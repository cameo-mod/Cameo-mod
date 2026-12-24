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
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>ARMY-ONE-ISSUER-01 B2 (row sq_one_issuer; design 02 section 2): the order gate judges only the listed issuers against the B1 duty map.</summary>
	[TestFixture]
	public sealed class SqOneIssuerTest02
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		const string Bots = "mods/CA/Traits/BotModules/";

		static DutyHold Hold(ArmyDuty duty, int seq = DutyHold.NoSeq, bool core = false) => new(duty, seq, core, 0);

		const string Issuer = "SendUnitToAttackBotModule";

		[Test]
		public void SendUnitToAttackOnATeamPushUnitIsRefusedAndOnAPoolUnitPasses()
		{
			Assert.That(OneIssuerRule.Refuse(Issuer, Hold(ArmyDuty.TeamPush, seq: 4)), Is.EqualTo("duty_held:TeamPush"));
			Assert.That(OneIssuerRule.Refuse(Issuer, Hold(ArmyDuty.Idle)), Is.Null, "an idle pool unit passes");
			Assert.That(OneIssuerRule.Refuse(Issuer, Hold(ArmyDuty.None)), Is.Null);
		}

		[Test]
		public void EveryHeldDutyRefusesTheStandaloneAttackIssuer()
		{
			// StandaloneAttack ranks 6: it may take only the idle pool (7). Equal rank (Raid, a squad-manager StandaloneAttack wave) is another claim and is not taken.
			foreach (ArmyDuty duty in Enum.GetValues(typeof(ArmyDuty)))
			{
				if (duty == ArmyDuty.None || duty == ArmyDuty.Idle)
					continue;

				Assert.That(OneIssuerRule.Refuse(Issuer, Hold(duty)), Is.EqualTo("duty_held:" + duty), duty.ToString());
				Assert.That(OneIssuerRule.Refuse(Issuer, Hold(duty, seq: 3, core: true)), Is.EqualTo("duty_held:" + duty), duty + " (order, core)");
			}

			Assert.That(OneIssuerRule.IssuerIdentity, Is.Not.EqualTo((long)DutyHold.NoSeq), "never the same claim as a squad-manager wave without an order");
		}

		[Test]
		public void OnlyTheListedIssuerIsJudged()
		{
			Assert.That(OneIssuerRule.JudgedIssuers, Is.EqualTo(new[] { "SendUnitToAttackBotModule" }));
			Assert.That(OneIssuerRule.JudgedTypeOf("SendUnitToAttackBotModule"), Is.EqualTo(Issuer));
			Assert.That(OneIssuerRule.JudgedTypeOf("SendUnitToAttackBotModule@0"), Is.EqualTo(Issuer));
			Assert.That(OneIssuerRule.JudgedTypeOf("SendUnitToAttackBotModule@3"), Is.EqualTo(Issuer));
			Assert.That(OneIssuerRule.JudgedTypeOf("SendUnitToAttackBotModuleX@0"), Is.Null, "a longer type name is another type");
			Assert.That(OneIssuerRule.JudgedTypeOf(null), Is.Null);

			// Design 02 section 2.1: every other module is not judged (its lease decides); B2 never refuses a squad-manager order.
			foreach (var other in new[]
			{
				"SquadManagerBotModuleCA", "ScoutBotModule", "UnitRepairBotModule", "CratePickupBotModule", "BeaconResponderBotModule", "DeployBotModule", "EngineerBotModule",
				"GarrisonContestBotModule", "LoadGarrisonerBotModuleCA", "McvSafeBotModule", "HarvesterBotModuleCA", "FransGroundCommanderBotModule",
			})
			{
				Assert.That(OneIssuerRule.JudgedTypeOf(other + "@0"), Is.Null, other);
				Assert.That(OneIssuerRule.Refuse(other, Hold(ArmyDuty.TeamPush, seq: 1)), Is.Null, other);
			}
		}

		[Test]
		public void B2IsOffInCodeArmedInTheSixGenericBlocksAndInertWithoutB1()
		{
			Assert.That(AblationIds.SqOneIssuer, Is.EqualTo("sq_one_issuer"));
			Assert.That(Source(Bots + "SquadManagerBotModuleCAInfo.OneIssuer.cs"), Does.Contain("public readonly bool SqOneIssuer = false;"));
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), @"\n\t\tSqOneIssuer: true\n").Count, Is.EqualTo(6), "armed in the six generic blocks, not in classic");

			var view = Source(Bots + "SquadManagerBotModuleCA.OneIssuer.cs");
			Assert.That(view, Does.Contain("internal bool SqOneIssuerOn => !IsTraitDisabled && Info.SqOneIssuer && SqRankEnforceOn && !ablateSqOneIssuer.Off(Player, AblationIds.SqOneIssuer);"),
				"N3: the code gate on B1");
			Assert.That(view, Does.Contain("public partial class SquadManagerBotModuleCA : IBotDutyView"));
			Assert.That(view, Does.Contain("if (DutyStale(unit, entry))\n\t\t\t\treturn false;"), "a stale claim holds nothing for B2 either");

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  sq_one_issuer: restraint "));
			Assert.That(switches, Does.Contain("\n  sq_one_issuer: [sq_rank_enforce]"));
			Assert.That(switches, Does.Contain("\n    SquadManagerBotModuleCA:\n      SqOneIssuer: true\n"));
		}

		[Test]
		public void TheGateJudgesInTheEvaluationAndCountsInTheRecord()
		{
			var bot = Source("mods/Cameo/Traits/ModularBot.cs");
			var evaluate = bot.Substring(bot.IndexOf("GatePlan GateEvaluate(", StringComparison.Ordinal));
			evaluate = evaluate.Substring(0, evaluate.IndexOf("bool GateHoldersUnchanged(", StringComparison.Ordinal));

			// After the registry (classic, no registry: untouched) and before every lease read.
			var registryNull = evaluate.IndexOf("if (registry == null)\n\t\t\t\t\treturn true;", StringComparison.Ordinal);
			var duty = evaluate.IndexOf("if (DutyHeldBy(issuer, unit) is { } dutyWhy)", StringComparison.Ordinal);
			var leaseOf = evaluate.IndexOf("((IBotUnitLeases)registry).LeaseOf(unit)", StringComparison.Ordinal);
			Assert.That(registryNull, Is.GreaterThan(0));
			Assert.That(duty, Is.GreaterThan(registryNull));
			Assert.That(leaseOf, Is.GreaterThan(duty));
			Assert.That(evaluate, Does.Contain("(dutyHeld ??= new List<(Actor Unit, string Why)>()).Add((unit, dutyWhy));\n\t\t\t\t\treturn false;"));
			Assert.That(evaluate, Does.Contain("DutyHeld = dutyHeld };"));
			Assert.That(evaluate, Does.Not.Contain("RecordDutyHeld("), "the evaluation writes nothing");

			var record = bot.Substring(bot.IndexOf("void GateRecord(GatePlan plan)", StringComparison.Ordinal));
			Assert.That(record, Does.StartWith("void GateRecord(GatePlan plan)\n\t\t{\n\t\t\t// A recalled attack never entered lease arbitration.\n\t\t\tif (plan.Withdrawn)\n\t\t\t\treturn;\n\n\t\t\tif (plan.DutyHeld != null)\n\t\t\t\tforeach (var (unit, why) in plan.DutyHeld)\n\t\t\t\t\tRecordDutyHeld(plan.Issuer, unit, why);"));

			var gate = Source("mods/Cameo/Traits/ModularBot.DutyGate.cs");
			Assert.That(Regex.Matches(gate, @"TraitsImplementing<IBotDutyView>\(\)").Count, Is.EqualTo(1));
			Assert.That(gate, Does.Contain("dutyViews ??= player.PlayerActor.TraitsImplementing<IBotDutyView>().ToArray();"), "one resolve");
			Assert.That(gate, Does.Contain("var issuerType = OneIssuerRule.JudgedTypeOf(issuer);\n\t\t\tif (issuerType == null)\n\t\t\t\treturn null;"), "an unlisted issuer stops at the prefix test");
			Assert.That(gate, Does.Contain(".Str(\"topic\", \"duty_held\")"));
			Assert.That(gate, Does.Contain("if (dutyHeldLogged.TryGetValue(key, out var last) && now - last < 250)\n\t\t\t\treturn;"), "rate-limited per issuer and unit");
		}
	}
}
