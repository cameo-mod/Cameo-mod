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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// WIRE-FIX-01 A1 (audit 4b7e17bf; design WIRE_FIX_01_A1_SELF_ABILITY_DESIGN_02 865cb2f8; Sonnet e229aa26 C4): a unit's own ability order passes the order gate
	// although a squad holds the unit, at most once per gap, and the deploy toggle only in the deploy direction. Playtest E refused 55 such orders (52 on one unit type).
	// The rule is world-free; the gate wiring needs a world, so it is pinned at its site.
	[TestFixture]
	public sealed class BotSelfAbilityTest
	{
		const string Ext = "ExternalBotOrdersManager@0";
		const string Deploy = "GrantConditionOnDeploy";
		const string Timed = "GrantTimedConditionOnDeploy";
		const string Detonate = "Detonate";
		const int Gap = 250;

		static readonly HashSet<string> Armed = [Deploy, Timed, Detonate];

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Section(string text, string from, string to)
		{
			var a = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), from);
			var b = text.IndexOf(to, a + from.Length, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), to);
			return text.Substring(a, b - a);
		}

		static bool Pass(string issuer, string order, bool hasTarget = false, bool grouped = false, bool isPlayerActor = false, ICollection<string> armed = null,
			bool undeployed = true, int? last = null, int now = 1000) =>
			BotSelfAbility.SelfAbilityPass(issuer, order, hasTarget, grouped, isPlayerActor, armed ?? Armed, undeployed, last, now, Gap);

		[TestCase(Deploy)]
		[TestCase(Timed)]
		[TestCase(Detonate)]
		public void TheThreeArmedOrdersPassFromTheExternalManagerWithNoTarget(string order)
		{
			Assert.That(Pass(Ext, order), Is.True, "no earlier pass");
			Assert.That(Pass("ExternalBotOrdersManager", order), Is.True, "the bare type name is the same issuer");
			Assert.That(Pass(Ext, order, last: 1000 - Gap), Is.True, "exactly one gap ago is open");
			Assert.That(Pass(Ext, order, last: 1000 - Gap + 1), Is.False, "inside the gap");
		}

		[TestCase("Move")]
		[TestCase("AttackMove")]
		[TestCase("PortableChronoTeleport")]
		[TestCase("Unload")]
		[TestCase(null)]
		public void AnOrderThatIsNotOnTheListNeverPasses(string order)
		{
			Assert.That(Pass(Ext, order), Is.False);
		}

		[Test]
		public void EveryOtherRuleRefusesOnItsOwn()
		{
			Assert.That(Pass("SquadManagerBotModuleCA@1", Deploy), Is.False, "another issuer");
			Assert.That(Pass(null, Deploy), Is.False, "an unattributed order");
			Assert.That(Pass(Ext, Deploy, hasTarget: true), Is.False, "an order with a target is not the unit's own ability");
			Assert.That(Pass(Ext, Deploy, grouped: true), Is.False, "a grouped order");
			Assert.That(Pass(Ext, Deploy, isPlayerActor: true), Is.False, "the player actor");
			Assert.That(Pass(Ext, Deploy, armed: new HashSet<string>()), Is.False, "row off: an empty list");
			Assert.That(BotSelfAbility.SelfAbilityPass(Ext, Deploy, false, false, false, null, true, null, 1000, Gap), Is.False, "no list");
		}

		[Test]
		public void TheDeployToggleOnlyPassesInTheDeployDirection()
		{
			// C4: the order deploys an undeployed unit and UNDEPLOYS a deployed one, so a unit that is deployed (or on its way) gets no pass: it would be folded up in mid-fight.
			Assert.That(Pass(Ext, Deploy, undeployed: false), Is.False);
			Assert.That(BotSelfAbility.Candidate(Ext, Deploy, false, false, false, Armed, false), Is.False, "and it is not a capped candidate either");
			Assert.That(Pass(Ext, Timed, undeployed: false), Is.True, "the timed deploy has its own cooldown");
			Assert.That(Pass(Ext, Detonate, undeployed: false), Is.True, "a detonation is one-shot");
		}

		[Test]
		public void TheGapIsClampedToItsBounds()
		{
			Assert.That(BotSelfAbility.ClampGap(0), Is.EqualTo(25));
			Assert.That(BotSelfAbility.ClampGap(250), Is.EqualTo(250));
			Assert.That(BotSelfAbility.ClampGap(99999), Is.EqualTo(1500));
			Assert.That(BotSelfAbility.GapOpen(990, 1000, 0), Is.False, "a zero gap is 25 ticks, never 'always'");
			Assert.That(BotSelfAbility.GapOpen(975, 1000, 0), Is.True);
			Assert.That(BotSelfAbility.GapOpen(null, 0, Gap), Is.True);
		}

		// The gate as ModularBot runs it: judge with the stored stamp, stamp only when the order passed.
		static int Replay(BotSelfAbilityStamps<int> stamps, int unit, IEnumerable<int> ticks, ICollection<string> armed, out int capped)
		{
			var passes = 0;
			capped = 0;
			foreach (var now in ticks)
			{
				if (!BotSelfAbility.Candidate(Ext, Timed, false, false, false, armed, true))
					continue;

				if (BotSelfAbility.GapOpen(stamps.LastPass(unit), now, Gap))
				{
					stamps.NotePass(unit, now);
					passes++;
				}
				else
					capped++;
			}

			return passes;
		}

		[Test]
		public void FiftyOneOrdersOnOneUnitBecomeAHandfulAndASecondUnitIsNotAffected()
		{
			// Playtest E: one defence rig drew 51 orders. Here: one every 40 ticks.
			var ticks = Enumerable.Range(0, 51).Select(i => 5000 + i * 40).ToArray();
			var span = ticks[^1] - ticks[0];
			var stamps = new BotSelfAbilityStamps<int>();

			var passes = Replay(stamps, 3598, ticks, Armed, out var capped);
			Assert.That(passes, Is.LessThanOrEqualTo(1 + span / Gap));
			Assert.That(passes, Is.EqualTo(8), "ticks 5000, 5280, 5560, ... : the first order at or after each gap");
			Assert.That(passes + capped, Is.EqualTo(51));

			// The other rig of that game: its one order passes although the first unit was stamped a moment ago.
			Assert.That(Replay(stamps, 2803, [ticks[^1] + 1], Armed, out capped), Is.EqualTo(1));
			Assert.That(capped, Is.Zero);
		}

		[Test]
		public void ACappedOrderDoesNotMoveTheWindow()
		{
			var stamps = new BotSelfAbilityStamps<int>();
			Assert.That(Replay(stamps, 1, [1000, 1100, 1200, 1249], Armed, out var capped), Is.EqualTo(1));
			Assert.That(capped, Is.EqualTo(3));
			Assert.That(stamps.LastPass(1), Is.EqualTo(1000), "still the tick of the pass");
			Assert.That(Replay(stamps, 1, [1250], Armed, out _), Is.EqualTo(1), "so the gap ends 250 ticks after the pass, not after the last refused order");
		}

		[Test]
		public void RowOffIsMaster()
		{
			var stamps = new BotSelfAbilityStamps<int>();
			var ticks = Enumerable.Range(0, 55).Select(i => i * 40);
			Assert.That(Replay(stamps, 1, ticks, new HashSet<string>(), out var capped), Is.Zero, "no order passes");
			Assert.That(capped, Is.Zero, "none is a candidate, so the ordinary verdict refuses all 55 as before");
			Assert.That(stamps.Count, Is.Zero, "and no stamp is written");
			Assert.That(Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs"), Does.Contain("public readonly HashSet<string> SelfAbilityOrders = [];"), "the default is the empty list");
			Assert.That(Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs"), Does.Contain("public readonly int SelfAbilityMinGapTicks = 250;"));
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("SelfAbilityOrders: GrantTimedConditionOnDeploy, GrantConditionOnDeploy\n"), "DEPLOY-ABILITY-01 successor + INFANTRY-DEPLOY-01 step 1 (USER 2026-12-22): the timed order and the deploy toggle are both armed");
			Assert.That(Source("packaging/ai.yaml"), Does.Not.Contain("SelfAbilityOrders: GrantConditionOnDeploy\n"), "the deploy toggle is never armed alone; it rides beside the timed order");
		}

		[Test]
		public void ASquadHeldCurtainsTimedDeployPassesAndTheRestIsStillRefused()
		{
			// DEPLOY-ABILITY-01 (Orchestrator ruling): the pass ignores the holder, so a squad-held unit's timed deploy passes; the module's other
			// orders, targeted or grouped orders, another module's timed order, and a second use inside the gap are all still refused.
			const string TimedIssuer = "DeployBotModule@0";
			Assert.That(Pass(TimedIssuer, Timed), Is.True, "a squad-held curtain's timed deploy passes");
			Assert.That(Pass(TimedIssuer, Timed, last: 1000 - Gap + 1), Is.False, "once per gap, as for every self-ability");
			Assert.That(Pass(TimedIssuer, Timed, hasTarget: true), Is.False, "a targeted order is not the unit's own");
			Assert.That(Pass(TimedIssuer, Timed, grouped: true), Is.False, "a grouped order is not the unit's own");
			Assert.That(Pass(TimedIssuer, Deploy), Is.False, "the module's deploy toggle is still refused");
			Assert.That(Pass(TimedIssuer, Detonate), Is.False, "the module's other orders are still refused");
			Assert.That(Pass("SquadManagerBotModuleCA@0", Timed), Is.False, "another module's timed order is still refused");
		}

		[Test]
		public void TheStampOfAGoneUnitIsDroppedAndSoIsOneTooOldToCapAnything()
		{
			var stamps = new BotSelfAbilityStamps<int>();
			stamps.NotePass(1, 1000);
			stamps.NotePass(2, 1000);
			stamps.NotePass(3, 100);
			Assert.That(stamps.Prune(1600, u => u == 2), Is.EqualTo(2), "unit 2 is dead; unit 3's stamp is 1500 ticks old");
			Assert.That(stamps.LastPass(1), Is.EqualTo(1000));
			Assert.That(stamps.LastPass(2), Is.Null);
			Assert.That(stamps.LastPass(3), Is.Null);
			Assert.That(stamps.Count, Is.EqualTo(1));
		}

		// A1 LC1: the two counters reach the DEV game log (they had no reader), and a change in them alone writes the line.
		[Test]
		public void TheLeaseSummaryLineCarriesThePassAndCappedCounters()
		{
			var registry = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			Assert.That(registry, Does.Contain("var summary = (table.Count, Claims, Denied, Expired, Gone, SelfAbilityPasses, SelfAbilityCapped);"));
			Assert.That(registry, Does.Contain("gone {Gone}, self-ability passes {SelfAbilityPasses}, capped {SelfAbilityCapped} at tick {world.WorldTick}"));
			Assert.That(registry, Does.Contain("if (summary != lastSummary)"));

			// The line keeps its head, which the round-trip check counts.
			Assert.That(registry, Does.Contain("LC1 leases: {table.Count} held, claims {Claims}"));
		}

		[Test]
		public void TheGateReadsInTheEvaluationAndWritesOnlyInTheRecordStep()
		{
			var bot = Source("mods/Cameo/Traits/ModularBot.cs");
			var evaluate = Section(bot, "GatePlan GateEvaluate(", "bool GateHoldersUnchanged(");

			// Next to the Unload exception and before the lease is read.
			var unload = evaluate.IndexOf("IsTransportSelfUnload(issuer", StringComparison.Ordinal);
			var self = evaluate.IndexOf("BotModules.BotSelfAbility.Candidate(issuer", StringComparison.Ordinal);
			var leaseOf = evaluate.IndexOf("var lease = ((IBotUnitLeases)registry).LeaseOf(unit);", StringComparison.Ordinal);
			Assert.That(unload, Is.GreaterThan(0));
			Assert.That(self, Is.GreaterThan(unload));
			Assert.That(leaseOf, Is.GreaterThan(self));

			// AIR-DROP-RAID-01 (build 5 row 51): one earlier read, inside the Unload exception only (a craft the squad manager flies as a drop is not unloaded by another issuer).
			// It is a read, it sits before the self-ability test, and no third read of the lease table exists in the evaluation.
			var flight = evaluate.IndexOf("if (((IBotUnitLeases)registry).LeaseOf(unit) is BotLease flight &&", StringComparison.Ordinal);
			Assert.That(flight, Is.GreaterThan(unload));
			Assert.That(flight, Is.LessThan(self));
			Assert.That(evaluate.Split("((IBotUnitLeases)registry).LeaseOf(unit)").Length - 1, Is.EqualTo(2));

			// The unit's own order only: one subject, not a group; the row is read first so an empty list costs one count.
			Assert.That(evaluate, Does.Contain("if (ri.SelfAbilityOrders.Count > 0 && o.Subject == unit && o.GroupedActors == null"));
			Assert.That(evaluate, Does.Contain("o.Target.Type != TargetType.Invalid, false, unit == player.PlayerActor,"));
			Assert.That(evaluate, Does.Contain("o.OrderString != BotModules.BotSelfAbility.DeployOrder || IsUndeployed(unit)"));
			Assert.That(evaluate, Does.Contain("BotModules.BotSelfAbility.GapOpen(registry.LastSelfAbilityPass(unit), world.WorldTick, ri.SelfAbilityMinGapTicks)"));

			// The evaluation is still free of writes (a deferred order leaves no trace): no stamp and no count there.
			Assert.That(evaluate, Does.Not.Contain("NoteSelfAbility"));
			Assert.That(evaluate, Does.Contain("deploy.DeployState != DeployState.Undeployed"));
			Assert.That(evaluate, Does.Contain("if (deploy.DeployState != DeployState.Undeployed || !deploy.Info.UndeployOnMove)"), "the toggle passes only for an undeployed unit that undeploys on move (INFANTRY-DEPLOY-01 step 1, _02)");
			Assert.That(evaluate, Does.Contain("(order.OrderTrigger & (OrderTriggers.Periodically | OrderTriggers.BecomingIdle)) != 0"), "a unit whose toggle is sent periodically or when idle stays out (Orchestrator ruling)");

			var record = Section(bot, "void GateRecord(GatePlan plan)", "void RecordLeaseConflict(");
			Assert.That(record, Does.Contain("if (plan.SelfAbilityPassed != null && plan.Gated != null)\n\t\t\t\tregistry.NoteSelfAbilityPass(plan.SelfAbilityPassed);"));
			Assert.That(record, Does.Contain("if (plan.SelfAbilityInGap != null && plan.Gated == null)\n\t\t\t\tregistry.NoteSelfAbilityCapped();"));
			Assert.That(bot.Split("NoteSelfAbilityPass(").Length - 1, Is.EqualTo(1), "one writer of the stamp");

			// The pass changes no lease: the registry methods it calls touch the stamp table and two counters only.
			var registry = Source("mods/Cameo/Traits/BotModules/BotUnitLeaseRegistry.cs");
			var note = Section(registry, "public void NoteSelfAbilityPass(Actor unit)", "public BotUnitLeaseRegistry(Actor self");
			Assert.That(note, Does.Not.Contain("table."));
			Assert.That(registry, Does.Contain("selfAbility.Prune(world.WorldTick, LifecycleOn ? LifecycleGone : IsGone);"), "pruned with the lease prune, by the same meaning of gone");
		}
	}
}
