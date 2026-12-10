#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// ENGT-ORDERS: the Frans transport provider acts on actors ONLY through orders (a bot runs on the host alone; a direct actor
	// call would desync a multiplayer game). Source-text pins, no World fixture exists for this module. WIRE-FIX-01 A7 armed the
	// tier grant: the pins below also hold the grant list, the one-engineer run cap, the provider caps and the retired switch row.
	[TestFixture]
	public sealed class EngtOrdersTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// Code only: whole-line // comments and trailing // comments are dropped (the module explains itself in comments that name the banned calls).
		static string Code(string text) => string.Join("\n", text.Split('\n').Select(line =>
		{
			var i = line.IndexOf("//", StringComparison.Ordinal);
			return i >= 0 ? line[..i] : line;
		}));

		static string Frans() => Code(Source("mods/Fransbot/Traits/FransTransportCommanderBotModule.cs"));

		[Test]
		public void TheTransportModuleCallsNoActivityOrOrderApiOnAnActorDirectly()
		{
			var code = Frans();
			foreach (var banned in new[] { "CancelActivity", "QueueActivity", "QueueChild", "SetTargetLine", "IssueOrder(", "ResolveOrder(", "world.IssueOrder", ".Cancel(", "new Move(", "new Land(", "new Enter(", "new Wait(", "new Attack(" })
				Assert.That(code, Does.Not.Contain(banned), banned);
		}

		[Test]
		public void EveryOrderTheModuleBuildsIsQueuedOnTheBotNeverResolvedOnTheActor()
		{
			var code = Frans();
			var lines = code.Split('\n').Where(line => line.Contains("new Order(", StringComparison.Ordinal)).ToList();
			Assert.That(lines, Has.Count.EqualTo(18), "the 18 actor commands of the module (Stop, Move, SetUnitStance, Land, EnterTransport, Unload, Attack)");
			foreach (var line in lines)
				Assert.That(line, Does.Contain("QueueOrder("), "an Order that is not handed to the bot: " + line.Trim());

			var verbs = Regex.Matches(code, "new Order\\((?:\"(?<verb>[A-Za-z]+)\"|finalLeg \\? \"Land\" : \"Move\")").Select(m => m.Groups["verb"].Success ? m.Groups["verb"].Value : "LandOrMove").Distinct().OrderBy(v => v).ToList();
			Assert.That(verbs, Is.EqualTo(new[] { "Attack", "EnterTransport", "Land", "LandOrMove", "Move", "SetUnitStance", "Stop", "Unload" }));
		}

		[Test]
		public void EveryDeferredOrderPathGoesThroughTheIssuerGate()
		{
			var code = Frans();
			Assert.That(code, Does.Contain("string IssuerName => issuerName ??= BotIssuer.Of(this, player.PlayerActor);"));
			Assert.That(code, Does.Contain("using var _ = BotIssuer.IssueAs(IssuerName);"));
			Assert.That(Regex.Matches(code, "IssueAs\\(IssuerName\\)").Count, Is.GreaterThanOrEqualTo(8), "the Tick/entry points that issue orders each charge the issuer");
		}

		const string ArmedBots = "noob, easiest, veryeasy, easy, medium, hard, veryhard, brutal, challenger, unbeatable, cameogod, "
			+ "exploit_rush, exploit_turtle, exploit_guerrilla, exploit_expansion, exploit_steamroller, exploit_tech";

		// The Bots list of one GrantConditionOnBotOwner@<grant> block of ai.yaml.
		static string[] BotsOf(string ai, string grant)
		{
			var m = Regex.Match(ai, "\tGrantConditionOnBotOwner@" + Regex.Escape(grant) + ":\n\t\tCondition: [^\n]+\n\t\tBots: (?<bots>[^\n]+)\n");
			Assert.That(m.Success, Is.True, "no grant block " + grant);
			return m.Groups["bots"].Value.Split(',').Select(b => b.Trim()).ToArray();
		}

		// One top-level trait block (one tab deep) of a yaml file, up to the next trait at the same depth.
		static string Block(string yaml, string trait)
		{
			var a = yaml.IndexOf("\n\t" + trait + ":\n", StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThan(0), "no block " + trait);
			var rest = yaml[(a + 1)..];
			var end = Regex.Match(rest[1..], "\n\t[A-Za-z]");
			return end.Success ? rest[..(end.Index + 2)] : rest;
		}

		// FRANS-GRANT-RM-01 (Orchestrator ruling c, 12-10): no tier or personality bot runs a Frans SERVICE module; the transport provider is the one listed exception
		// and it counts only enabled services. A Frans module runs on a tier bot when its gate is missing or names a condition some non-fransbot bot type is granted.
		[Test]
		public void TierBotsRunNoFransServiceModuleAndTheTransportProviderIsTheOnlyFransModule()
		{
			var ai = Source("packaging/ai.yaml");
			Assert.That(BotsOf(ai, "inc3f1"), Is.EqualTo(new[] { "fransbot" }), "the Frans services grant names fransbot only");

			var tierConditions = Regex.Matches(ai, "\tGrantConditionOnBotOwner@[A-Za-z0-9_]+:\n\t\tCondition: (?<condition>[^\n]+)\n\t\tBots: (?<bots>[^\n]+)\n")
				.Where(m => m.Groups["bots"].Value.Split(',').Select(b => b.Trim()).Any(b => b != "fransbot"))
				.Select(m => m.Groups["condition"].Value.Trim())
				.ToHashSet();
			Assert.That(tierConditions, Does.Contain("genericbot"));
			Assert.That(tierConditions, Does.Contain("engt-transport"));
			Assert.That(tierConditions, Does.Not.Contain("inc3_frans_services"));
			Assert.That(tierConditions, Does.Not.Contain("enable-fransbot"));

			var frans = Source("packaging/fransbot.yaml");
			var modules = Regex.Matches(frans, "(?<=\n)\t(?<name>Frans[A-Za-z0-9]+(?:@[A-Za-z0-9_]+)?):\n(?<body>(?:\t\t[^\n]*\n)*)");
			Assert.That(modules.Count, Is.GreaterThanOrEqualTo(20), "the Frans module blocks were not found");
			var onTierBots = modules
				.Where(module =>
				{
					var gate = Regex.Match(module.Groups["body"].Value, "\t\tRequiresCondition: (?<gate>[^\n]+)\n");
					if (!gate.Success)
						return true;

					Assert.That(gate.Groups["gate"].Value, Does.Not.Match("[!&]"), module.Groups["name"].Value + ": this check reads only plain `a || b` gates");
					return Regex.Matches(gate.Groups["gate"].Value, "[A-Za-z_][A-Za-z0-9_-]*").Any(name => tierConditions.Contains(name.Value));
				})
				.Select(module => module.Groups["name"].Value)
				.ToArray();
			Assert.That(onTierBots, Is.EqualTo(new[] { "FransTransportCommanderBotModule" }), "the one Frans module a tier bot runs");

			var code = Frans();
			Assert.That(code, Does.Contain("static T Live<T>(T service) where T : class => service != null && service.IsTraitEnabled() ? service : null;"));
			Assert.That(code, Does.Contain("strategicMapService = Live(mountedStrategicMapService);"));
			Assert.That(code, Does.Contain("combatIntelService = Live(mountedCombatIntelService);"));
			Assert.That(code, Does.Contain("riskModelService = Live(mountedRiskModelService) ?? NullFransRiskModelService.Instance;"));
			Assert.That(Regex.Matches(code, "RefreshLiveServices\\(\\);").Count, Is.EqualTo(2), "at bot enable and at the top of every bot tick");
			Assert.That(Regex.Matches(code, "= self\\.TraitsImplementing<IFrans(RiskModel|CombatIntel|StrategicMap|General|CommandBid|AmphibiousExpansion)Service>\\(\\)\\.FirstOrDefault\\(\\);").Count, Is.EqualTo(6),
				"the six lookups keep the mounted module; none is read without Live");
			Assert.That(Regex.Matches(code, "\\b(riskModel|combatIntel|strategicMap|general|commandBid|amphibiousExpansion)Service = self\\.").Count, Is.EqualTo(0), "no live field is set from a plain lookup");
		}

		[Test]
		public void TheTierGrantIsArmedAndTheStaleDirectSitesClaimIsGone()
		{
			var ai = Source("packaging/ai.yaml");
			Assert.That(ai, Does.Contain("\tGrantConditionOnBotOwner@engttransport:\n\t\tCondition: engt-transport\n\t\tBots: " + ArmedBots + "\n"), "WIRE-FIX-01 A7: the grant is armed");
			Assert.That(ai, Does.Not.Contain("touches actors DIRECTLY"));
			Assert.That(ai, Does.Not.Contain("DISARMED by default"));
			Assert.That(ai, Does.Contain("ENGT-ORDERS"));
		}

		[Test]
		public void TheGrantListIsTheFransServicesListAndCoversEveryGenericBot()
		{
			var ai = Source("packaging/ai.yaml");
			var armed = BotsOf(ai, "engttransport");
			Assert.That(armed, Is.EqualTo(ArmedBots.Split(',').Select(b => b.Trim()).ToArray()), "the 11 tiers and the six personalities");

			var generic = Regex.Matches(ai, "\tGrantConditionOnBotOwner@[A-Za-z0-9]+:\n\t\tCondition: genericbot\n\t\tBots: (?<bots>[^\n]+)\n")
				.SelectMany(m => m.Groups["bots"].Value.Split(',').Select(b => b.Trim())).Distinct().ToList();
			Assert.That(generic, Has.Count.GreaterThanOrEqualTo(17), "the genericbot grants were not found");
			foreach (var bot in generic)
				Assert.That(armed, Does.Contain(bot), "a genericbot holder runs the drop scheduler with no provider: " + bot);

			Assert.That(armed, Does.Not.Contain("classic"), "classic has no scheduler and no lease registry");
			Assert.That(armed, Does.Not.Contain("fransbot"), "fransbot arms the module through enable-fransbot");
		}

		[Test]
		public void ARunCarriesOneEngineerUntilTheTransportModuleIsRunAware()
		{
			var block = Block(Source("packaging/ai.yaml"), "EngineerBotModule");
			Assert.That(block, Does.Contain("\t\tUseDropScheduler: true\n"));
			Assert.That(block, Does.Contain("\t\tTransportRunMax: 1\n"), "lift this only with the commit that makes the passenger sites run-aware");

			// The site that makes a run of several unsafe: the leg-loaded test reads the one mission passenger.
			Assert.That(Frans(), Does.Contain("return IsLegPassengerLoaded(mission, mission?.Passenger);"),
				"the transport module changed its passenger test: re-check TransportRunMax");
		}

		[Test]
		public void TheProviderConditionAndItsCapsAreSet()
		{
			var block = Block(Source("packaging/fransbot.yaml"), "FransTransportCommanderBotModule");
			Assert.That(block, Does.Contain("\t\tRequiresCondition: enable-fransbot || engt-transport\n"));
			Assert.That(block, Does.Contain("\t\tMaximumGroundTransportsPerType: 1\n"));
			Assert.That(block, Does.Contain("\t\tMaximumAirTransports: 1\n"));
		}

		[Test]
		public void TransportProductionHasOneRequestSiteAndNoQueueOfItsOwn()
		{
			var code = Frans();
			Assert.That(Regex.Matches(code, "\\.RequestUnitProduction\\(").Count, Is.EqualTo(1), "transports are bought through UnitBuilder at one site");
			Assert.That(code, Does.Not.Contain("StartProduction"), "the module must not start production itself");
		}

		[Test]
		public void TheAmphibiousServiceCannotMeetANullTransportService()
		{
			// C6: the MCV manager and the transport module share one RequiresCondition world; a missing provider is a load-time throw, never a null read.
			var code = Code(Source("mods/Fransbot/Traits/FransMcvExpansionManagerBotModule.cs"));
			Assert.That(Regex.Matches(code, "\\btransportService = ").Count, Is.EqualTo(1), "one assignment, in Created");
			Assert.That(Regex.IsMatch(code, "transportService = self\\.TraitsImplementing<IFransCaptureTransportService>\\(\\)\\.FirstOrDefault\\(\\)\\s*\\?\\? throw new InvalidOperationException\\("), Is.True,
				"the transport service is resolved once and a missing one throws");
		}

		// A7 C5: in the stand-down loop the ride check runs before the job is removed, stopped or released.
		[Test]
		public void TheSupersedeStandDownLeavesARidingJobToTheProvider()
		{
			var code = Code(Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs"));
			var loop = code.IndexOf("CaptureRules.SupersedesCapture(job.Job == EngineerJob.Capture", StringComparison.Ordinal);
			var step = code.IndexOf("CaptureRules.SupersedeStepFor(job.ViaTransport, rideProvider != null, job.RunId != null, job.AbortRequested)", loop, StringComparison.Ordinal);
			var abort = code.IndexOf("rideProvider.RequestAbort(bot, job.RunId, a, \"superseded\")", loop, StringComparison.Ordinal);
			var remove = code.IndexOf("assigned.Remove(a);", loop, StringComparison.Ordinal);
			var stop = code.IndexOf("bot.QueueOrder(new Order(\"Stop\", a, false));", loop, StringComparison.Ordinal);
			Assert.That(loop, Is.GreaterThan(0));
			Assert.That(step, Is.GreaterThan(loop));
			Assert.That(abort, Is.GreaterThan(step));
			Assert.That(remove, Is.GreaterThan(abort), "the ride check and its abort come before the job is removed");
			Assert.That(stop, Is.GreaterThan(remove));
			Assert.That(code[step..remove], Does.Contain("if (step != CaptureRules.SupersedeStep.StandDown)"));
			Assert.That(code[step..remove], Does.Contain("job.AbortRequested = true;"));
		}

		[Test]
		public void TheIncrementRowIsRetired()
		{
			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(switches, Does.Not.Contain("\n  E_engt_transport:"), "the switch row is gone: the grant is a master default");
			Assert.That(switches, Does.Contain("# E_engt_transport: SHIPPED"));
		}
	}
}
