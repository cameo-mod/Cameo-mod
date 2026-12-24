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
	/// <summary>ATTACK-NET-PUBLISH-01 part A (row attack_net_publish_01): the net-fight test of the publish, the promotion and a second join. The cases are the USER games of 12-23.</summary>
	[TestFixture]
	public sealed class AttackNetPublish01Test
	{
		const string Bots = "mods/CA/Traits/BotModules/";
		const int ValueBar = 4500;
		const int JoinFloor = 3;
		const int HoldTicks = 1500;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Between(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), from);
			var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), to);
			return text[start..end];
		}

		static bool Publish(bool barsReady, int units, long value, bool estimate, bool fresh, long enemy, int now, int holdStart, bool allIn = false, bool cadence = true)
		{
			var verdict = AttackNetCA.Judge(allIn, estimate, fresh, AttackNetCA.Beats(value, enemy, AttackNetCA.Prior), barsReady && cadence, AttackNetCA.HoldOpen(now, holdStart, HoldTicks));
			return AttackNetCA.Ready(verdict, barsReady, units, value, JoinFloor, ValueBar);
		}

		[Test]
		public void G5At5401ElevenUnitsAgainstAStrongerSeenEnemyStayHome()
		{
			// 11 units / 4,500 passed the bars 9 / 4,500. With the enemy army seen and stronger, nothing is published.
			Assert.That(Publish(true, 11, 4500, true, true, 6000, 5401, -1), Is.False);
			Assert.That(AttackNetCA.Why(AttackNetCA.Judge(false, true, true, false, true, true)), Is.EqualTo("net_fight_short"));
		}

		[Test]
		public void G5At5401AnUnknownEnemyHoldsOnceThenTheBarsDecide()
		{
			// No fresh sighting: unknown, never zero. The estimate asks for more than the blob has, so the blob waits, at most the budget.
			Assert.That(Publish(true, 11, 4500, true, false, 6000, 5401, -1), Is.False, "the hold starts");
			Assert.That(AttackNetCA.Why(AttackNetCA.Judge(false, true, false, false, true, true)), Is.EqualTo("net_unknown_hold"));
			Assert.That(Publish(true, 11, 4500, true, false, 6000, 5401 + HoldTicks - 1, 5401), Is.False, "the last tick of the hold");
			Assert.That(Publish(true, 11, 4500, true, false, 6000, 5401 + HoldTicks, 5401), Is.True, "the budget is spent: today's bars decide");
			Assert.That(Publish(true, 11, 4500, true, false, 6000, 5401 + 5 * HoldTicks, 5401), Is.True, "a spent hold never starts again in the episode");
			Assert.That(Publish(false, 8, 4000, true, false, 6000, 5401, -1), Is.False, "a blob below the bars waits for the bars, and spends no hold");
			Assert.That(AttackNetCA.Judge(false, true, false, false, false, true), Is.EqualTo(AttackNetCA.Verdict.Bars));
			Assert.That(Publish(true, 11, 4500, true, false, 6000, 5401, -1, cadence: false), Is.True, "no order could go out on this pass: no hold starts, the cadence decides");
		}

		[Test]
		public void G5At6301ASecondJoinOfNineUnitsWorth2070IsHeld()
		{
			Assert.That(AttackNetCA.JoinPasses(false, true, false, false, 2070, ValueBar), Is.False, "unknown enemy: the group needs the value bar");
			Assert.That(AttackNetCA.JoinPasses(false, true, true, false, 2070, ValueBar), Is.False, "seen enemy the group does not beat");
			Assert.That(AttackNetCA.JoinPasses(false, true, true, AttackNetCA.Beats(2070, 1500, AttackNetCA.Prior), 2070, ValueBar), Is.True, "seen enemy the group beats");
			Assert.That(AttackNetCA.JoinPasses(true, true, false, false, 2070, ValueBar), Is.True, "a first join, a rally order and an all-in order are not asked");
			Assert.That(AttackNetCA.JoinPasses(false, false, false, false, 2070, ValueBar), Is.True, "no estimate: as before");
		}

		[Test]
		public void G4At9000EightStrongUnitsAgainstASeenWeakEnemyGo()
		{
			// 8.7k armed against 3.3k seen, fewer than 9 units: the unit bar no longer blocks, the value bar stays.
			Assert.That(Publish(false, 8, 8700, true, true, 3300, 9000, -1), Is.True);
			Assert.That(Publish(false, 8, 4400, true, true, 3300, 9000, -1), Is.False, "below the value bar");
			Assert.That(Publish(false, 2, 8700, true, true, 3300, 9000, -1), Is.False, "below the join floor");
			Assert.That(Publish(false, 8, 8700, true, false, 3300, 9000, -1), Is.False, "no fresh sighting lifts nothing");
		}

		[Test]
		public void TheAllInAndAMissingEstimateKeepTheBars()
		{
			Assert.That(Publish(true, 11, 4500, true, true, 60000, 9000, -1, allIn: true), Is.True, "LATEPUSH bypass");
			Assert.That(Publish(true, 11, 4500, false, false, 60000, 9000, -1), Is.True, "no armed estimate");
			Assert.That(Publish(false, 8, 8700, false, true, 0, 9000, -1), Is.False, "no armed estimate lifts nothing");
		}

		[TestCase(1000, 1000, 1000, true)]
		[TestCase(999, 1000, 1000, false)]
		[TestCase(700, 1000, 700, true)]
		[TestCase(700, 1000, 100, true)]
		[TestCase(1599, 1000, 1600, false)]
		[TestCase(1600, 1000, 9000, true)]
		[TestCase(0, 0, 1000, false)]
		[TestCase(1, 0, 1000, true)]
		public void TheMarginIsClamped(long own, long enemy, int margin, bool beats) =>
			Assert.That(AttackNetCA.Beats(own, enemy, margin), Is.EqualTo(beats));

		[Test]
		public void ASightingAgesWithThePass()
		{
			Assert.That(AttackNetCA.Fresh(int.MaxValue, 0, 1000), Is.False, "never seen");
			Assert.That(AttackNetCA.Fresh(900, 100, 1000), Is.True);
			Assert.That(AttackNetCA.Fresh(900, 101, 1000), Is.False, "the ticks since the estimate's pass count");
		}

		[Test]
		public void ALiftedOrderKeepsItsLiftAtTheJoinAndThePush()
		{
			// G4 t9000 again, after the publish: 8 units / 8,700 against the bars 9 / 4,500, join floor 3.
			var lifted = AttackNetCA.LiftedUnits(9, JoinFloor, true);
			Assert.That(lifted, Is.EqualTo(JoinFloor));
			Assert.That(WaveMinCA.Passes(8, 8700, lifted, ValueBar), Is.True, "the join gate reads the lifted bar before the push");
			Assert.That(TeamLeadCA.PushBarPassed(8, 8700, JoinFloor, TeamLeadCA.ArrivedBarUnits(lifted, 8, 80), ValueBar), Is.True, "the push bar: all eight arrived");
			Assert.That(TeamLeadCA.PushBarPassed(5, 5400, JoinFloor, TeamLeadCA.ArrivedBarUnits(lifted, 8, 80), ValueBar), Is.False, "the arrival share still holds");
			Assert.That(TeamLeadCA.PushBarPassed(8, 4400, JoinFloor, TeamLeadCA.ArrivedBarUnits(lifted, 8, 80), ValueBar), Is.False, "the value bar still holds");

			var plain = AttackNetCA.LiftedUnits(9, JoinFloor, false);
			Assert.That(WaveMinCA.Passes(8, 8700, plain, ValueBar), Is.False, "no lift, no change");
			Assert.That(AttackNetCA.LiftedUnits(2, JoinFloor, true), Is.EqualTo(2), "never above the bar it replaces");
			Assert.That(AttackNetCA.LiftedUnits(-1, JoinFloor, true), Is.EqualTo(-1), "a tier without a unit bar stays as it is");
		}

		[Test]
		public void APushedLiftedOrderLeavesLaterGroupsOnThePlainBars()
		{
			// Astra F1 (13739cdf): a persistent order stays open after its push. Before the push the lift acts (8 units / 8,700).
			Assert.That(AttackNetCA.LiftApplies(true, false), Is.True);
			var open = AttackNetCA.LiftedUnits(9, JoinFloor, AttackNetCA.LiftApplies(true, false));
			Assert.That(WaveMinCA.Passes(8, 8700, open, ValueBar), Is.True, "the lifted wave before its push");

			// After the push an independent group of 3 units / 4,500 (a fire rejoin, a new reinforcement) reads 9 / 4,500 again.
			Assert.That(AttackNetCA.LiftApplies(true, true), Is.False);
			var later = AttackNetCA.LiftedUnits(9, JoinFloor, AttackNetCA.LiftApplies(true, true));
			Assert.That(later, Is.EqualTo(9));
			Assert.That(WaveMinCA.Passes(3, 4500, later, ValueBar), Is.False, "an unrelated group gets no lift from the open order");
			Assert.That(WaveMinCA.Passes(8, 8700, later, ValueBar), Is.False, "nor does a later group of eight: it needs its own test");
			Assert.That(AttackNetCA.LiftApplies(false, false), Is.False, "no lift, no change");

			// The wave that left on the lift keeps going: formed no later than the push.
			Assert.That(AttackNetCA.WaveSquad(true, true, 100, 200), Is.True);
			Assert.That(AttackNetCA.WaveSquad(true, true, 200, 200), Is.True);
			Assert.That(AttackNetCA.WaveSquad(true, true, 201, 200), Is.False, "formed after the push");
			Assert.That(AttackNetCA.WaveSquad(true, true, -1, 200), Is.False, "no formed tick");
			Assert.That(AttackNetCA.WaveSquad(true, false, 100, -1), Is.False, "before the push the bars carry the lift");
			Assert.That(AttackNetCA.WaveSquad(false, true, 100, 200), Is.False, "an order without a lift");
		}

		[Test]
		public void AHeldLeaderIsReleasedWithTheEpisodeHoldInATeamGameOnly()
		{
			Assert.That(AttackNetCA.JoinReleased(true, false, true), Is.True, "a passing join is not touched");
			Assert.That(AttackNetCA.JoinReleased(false, true, AttackNetCA.HoldOpen(1000, 1000, 1500)), Is.False, "the hold has just started");
			Assert.That(AttackNetCA.JoinReleased(false, true, AttackNetCA.HoldOpen(2499, 1000, 1500)), Is.False);
			Assert.That(AttackNetCA.JoinReleased(false, true, AttackNetCA.HoldOpen(2500, 1000, 1500)), Is.True, "at most 1,500 ticks behind followers that went");
			Assert.That(AttackNetCA.JoinReleased(false, false, false), Is.False, "a 1v1 has no followers: G5 t6301 stays held");
		}

		[Test]
		public void ThePublishThePromotionAndTheOneJoinGateAskTheTest()
		{
			var lead = Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			var publish = Between(lead, "void TeamLeadPublish(TeamLeadTeam team, int now)", "void TeamLeadPromoteRally(");
			var bars = publish.IndexOf("var ready = TeamLeadCA.BlobReady(", StringComparison.Ordinal);
			var net = publish.IndexOf("ready = AttackNetReady(ready, readyBlob.Units, readyBlob.Value, barValue, allIn != null,", StringComparison.Ordinal);
			var due = publish.IndexOf("var why = TeamLeadCA.OrderDue(false, ready, now", StringComparison.Ordinal);
			Assert.That(bars, Is.GreaterThanOrEqualTo(0));
			Assert.That(net, Is.GreaterThan(bars), "after the bars");
			Assert.That(due, Is.GreaterThan(net), "before the order is due");
			Assert.That(publish, Does.Contain("AttackNetPublished(order, why != TeamLeadCA.PublishWhy.Gather);"));

			var promote = Between(lead, "void TeamLeadPromoteRally(", "void TeamLeadJoin(");
			Assert.That(promote, Does.Contain("if (!AttackNetReady(barsReady, units, value, minValue, order.AllIn, true, now, \"promote\", out _))\n\t\t\t\treturn;\n\n\t\t\tAttackNetPublished(order, true);"),
				"a promotion is an attack order: it ends the episode and carries a lift");

			var gate = Between(Source(Bots + "SquadManagerBotModuleCA.Pipeline02.cs"), "bool ArmyMayJoin()", "bool ArmyTeamPoolWaveMin(");
			var held = gate.IndexOf("if (!AttackNetJoin(order, World.WorldTick))\n\t\t\t\treturn false;", StringComparison.Ordinal);
			Assert.That(held, Is.GreaterThanOrEqualTo(0), "the one gate of both callers of CreateAttackForce");
			Assert.That(held, Is.LessThan(gate.IndexOf("return !ArmyJoinWaveMinOn || order.AllIn || ArmyTeamPoolWaveMin(order);", StringComparison.Ordinal)));

			var waveMin = Between(Source(Bots + "SquadManagerBotModuleCA.WaveMin.cs"), "(int Units, int Value) WaveMinBars()", "WaveMinTierBars() =>");
			Assert.That(waveMin, Does.Contain("if (AttackNetLifted)\n\t\t\t\treturn (AttackNetCA.LiftedUnits(units, Info.TeamLeadJoinMinUnits, true), value);"));

			var own = Source(Bots + "SquadManagerBotModuleCA.AttackNet.cs");
			Assert.That(own, Does.Contain("internal bool AttackNetOn => Info.AttackNetPublish && ArmyLaunchArbiterOn && WaveMinActive"), "only under the one launcher");
			Assert.That(own, Does.Contain("order.NetLift = attackNetLift;"));
			Assert.That(own, Does.Contain("teamLeadTeam.NetHoldStart = -1;"), "the hold clock is the team's");
			Assert.That(own, Does.Contain("AttackNetCA.LiftApplies(open.NetLift, open.Pushed);"), "the lift ends at the push");
			Assert.That(own, Does.Contain("+ (teamGame ? order.CommittedTotals().Value : 0);"), "followers under way count in a team game");
			Assert.That(own, Does.Contain("passes = AttackNetCA.JoinReleased(false, true, AttackNetCA.HoldOpen(now, teamLeadTeam.NetHoldStart, Info.AttackNetHoldTicks));"));

			var carries = Between(Source(Bots + "SquadManagerBotModuleCA.PushReinforce.cs"), "bool PushReinforceCarries(SquadCA s, TeamLeadOrder order, int now)", "order.EngagedTotals(");
			Assert.That(carries, Does.Contain("if (AttackNetWaveCarries(s, order))\n\t\t\t\treturn true;"), "the remnant rule of the lifted wave, and of no other group");
		}

		[Test]
		public void TheSwitchIsOffInCodeArmedInTheSixGenericBlocksAndTheMarginHasItsRow()
		{
			Assert.That(AblationIds.AttackNetPublish01, Is.EqualTo("attack_net_publish_01"));
			var own = Source(Bots + "SquadManagerBotModuleCA.AttackNet.cs");
			Assert.That(own, Does.Contain("public readonly bool AttackNetPublish = false;"));
			Assert.That(own, Does.Contain("public readonly int AttackNetHoldTicks = 1500;"));
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), @"\n\t\tAttackNetPublish: true\n").Count, Is.EqualTo(6), "the six generic blocks, not classic");

			var registry = Source("packaging/learnables.yaml") + "\n    end.of_file:\n";
			var row = Between(registry, "\n    " + AttackNetCA.Knob + ":\n        rank: 631\n", "\n    end.of_file:\n");
			Assert.That(row, Does.Contain($"\n        bounds: min={AttackNetCA.Min},max={AttackNetCA.Max},safety_floor={AttackNetCA.Min},unit=permille\n"));
			Assert.That(row, Does.Contain($"\n        prior: {AttackNetCA.Prior}\n"));
			Assert.That(row, Does.Contain("\n        switch: attack_net_publish_01\n"));
		}
	}
}
