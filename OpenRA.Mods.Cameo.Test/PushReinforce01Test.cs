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
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// PUSH-REINFORCE-01 (row push_reinforce_01; USER game 12-22: a running push with a large lead got no reinforcements, 8 idle units stayed home below the bar).
	// The rules are tested directly; the hooks, the arm and the switch row by pins.
	[TestFixture]
	public sealed class PushReinforce01Test
	{
		const string Ca = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static PushJoin Decide(int units, long value, int blobUnits, long blobValue, bool safe = true, int minUnits = 3) =>
			PushReinforceCA.Decide(units, value, blobUnits, blobValue, minUnits, true, 12, 6000, () => safe);

		[Test]
		public void AGroupBelowTheStartingBarJoinsALivingBlob()
		{
			// Game g5: 8 idle units below the 12-unit / 6,000 bar, a 20-unit push running.
			Assert.That(Decide(8, 4000, 20, 12000), Is.EqualTo(PushJoin.Join));
			Assert.That(Decide(3, 900, 20, 12000), Is.EqualTo(PushJoin.Join), "the learned minimum group");
		}

		[Test]
		public void TheBarForStartingAWaveStays()
		{
			Assert.That(Decide(8, 4000, 0, 0), Is.EqualTo(PushJoin.NoBlob), "no blob left: a new wave needs the full bar, through the old path");
			Assert.That(Decide(2, 4000, 20, 12000), Is.EqualTo(PushJoin.BelowGroup), "never a unit or two alone");
			Assert.That(Decide(3, 900, 4, 2000), Is.EqualTo(PushJoin.BelowWaveMin), "blob and group together must be a WAVE-MIN wave (7 units)");
			Assert.That(Decide(8, 1000, 6, 2000), Is.EqualTo(PushJoin.BelowWaveMin), "and in value (3,000)");
			Assert.That(PushReinforceCA.Decide(3, 900, 4, 2000, 3, false, 0, 0, () => true), Is.EqualTo(PushJoin.Join), "WAVE-MIN off: the group floor alone");
		}

		[Test]
		public void AnUnsafeWayKeepsTheGroupHomeAndIsAskedLast()
		{
			Assert.That(Decide(8, 4000, 20, 12000, safe: false), Is.EqualTo(PushJoin.RouteUnsafe));

			var asked = 0;
			Func<bool> route = () => { asked++; return true; };
			PushReinforceCA.Decide(8, 4000, 0, 0, 3, true, 12, 6000, route);
			PushReinforceCA.Decide(2, 4000, 20, 12000, 3, true, 12, 6000, route);
			PushReinforceCA.Decide(3, 900, 4, 2000, 3, true, 12, 6000, route);
			Assert.That(asked, Is.EqualTo(0), "the route is not sampled for a group that may not go anyway");
			PushReinforceCA.Decide(8, 4000, 20, 12000, 3, true, 12, 6000, route);
			Assert.That(asked, Is.EqualTo(1));
		}

		[Test]
		public void TheWayIsSampledEveryFourCellsWithTheGoal()
		{
			var cells = new List<CPos>();
			PushReinforceCA.LineCells(new CPos(10, 10), new CPos(50, 30), cells);
			Assert.That(cells, Has.Count.EqualTo(10));
			Assert.That(cells[0], Is.EqualTo(new CPos(14, 12)));
			Assert.That(cells[^1], Is.EqualTo(new CPos(50, 30)), "always the goal");

			PushReinforceCA.LineCells(new CPos(10, 10), new CPos(12, 11), cells);
			Assert.That(cells, Is.EqualTo(new[] { new CPos(12, 11) }), "a short way: the goal alone, and the list is reused");
		}

		[Test]
		public void TheFirstPartOfTheWayIsJudgedWithTheGroupAlone()
		{
			var cells = new List<CPos>();
			PushReinforceCA.LineCells(new CPos(0, 0), new CPos(32, 0), cells);
			Assert.That(cells, Has.Count.EqualTo(8));

			var values = new List<int>();
			Assert.That(PushReinforceCA.RouteSafe(cells, 4000, 12000, (c, v) => { values.Add(v); return true; }), Is.True);
			Assert.That(values, Is.EqualTo(new[] { 4000, 4000, 4000, 4000, 4000, 4000, 16000, 16000 }), "three quarters alone, then with the blob");

			// A threat of 5,000 on the way stops the group; the same threat at the blob does not.
			Assert.That(PushReinforceCA.RouteSafe(cells, 4000, 12000, (c, v) => c.X != 12 || v >= 5000), Is.False);
			Assert.That(PushReinforceCA.RouteSafe(cells, 4000, 12000, (c, v) => c.X != 32 || v >= 5000), Is.True);
		}

		[Test]
		public void TheHooksLeaveTheOldPathsWhereTheyWere()
		{
			var pipeline = Source(Ca + "SquadManagerBotModuleCA.Pipeline02.cs");
			var reinforce = pipeline[pipeline.IndexOf("void ArmyReinforce(IBot bot, TeamLeadOrder order, int now)", StringComparison.Ordinal)..];
			var hook = reinforce.IndexOf("if (PushReinforceSend(bot, order, now))\n\t\t\t\treturn;", StringComparison.Ordinal);
			Assert.That(hook, Is.GreaterThan(0));
			Assert.That(reinforce.IndexOf("if (LatePushHandover(bot, order, now) || LatePushReinforce(bot, order, now))\n\t\t\t\treturn;", StringComparison.Ordinal), Is.GreaterThan(hook));
			Assert.That(pipeline, Does.Contain("if (order.Pushed)\n\t\t\t\treturn TeamLeadAllInRejoinGroup();"), "the launch hold itself is unchanged");

			// _02 (Workhorse F1-F3): no launch through CreateAttackForce and no pass in the launch hold; the group is a squad of the order at once.
			Assert.That(Source(Ca + "SquadManagerBotModuleCA.V07.cs"), Does.Not.Contain("pushReinforce"));
			Assert.That(pipeline, Does.Contain("if (ArmyRemnantWaveMinOn && !engaged.AllIn && !ArmyWaveMinGroup(s.Units.Count, SquadValueOf(s)))\n\t\t\t\t{\n\t\t\t\t\t// PUSH-REINFORCE-01"),
				"the remnant gate text is unchanged");
			Assert.That(pipeline, Does.Contain("if (!PushReinforceCarries(s, engaged, now))\n\t\t\t\t\t{\n\t\t\t\t\t\tDiagnosticSquadEvent(s, \"army_remnant\""),
				"only a squad this step formed is judged by the blob");
			Assert.That(pipeline, Does.Contain("!order.Pushed || ArmyWaveMinGroup(s.Units.Count, SquadValueOf(s))"), "the join gate of a squad that is not of the order is unchanged");

			var glue = Source(Ca + "SquadManagerBotModuleCA.PushReinforce.cs");
			Assert.That(glue, Does.Not.Contain("CreateAttackForce"));
			Assert.That(glue, Does.Not.Contain("TeamLeadGatherStateCA"));
			Assert.That(glue, Does.Contain("if (!PushReinforceOn || !pushReinforceSquads.Contains(s))\n\t\t\t\treturn false;"), "row off or another squad: the old remnant rule");
			var form = glue.IndexOf("var squad = RegisterNewSquad(bot, SquadCAType.Rush);", StringComparison.Ordinal);
			Assert.That(form, Is.GreaterThan(glue.IndexOf("if (sent > 0)", StringComparison.Ordinal)), "no empty squad");
			Assert.That(glue.IndexOf("squad.TeamPushSeq = order.Seq;", StringComparison.Ordinal), Is.GreaterThan(form), "a squad of the pushed order from its first tick");
			Assert.That(glue, Does.Contain("if (ArmyFollowOrder(squad, order))\n\t\t\t\t\tsquad.FuzzyStateMachine.ChangeState(squad, new GroundUnitsAttackMoveStateCA(), false);"),
				"straight to the order's target, no rally leg");
			var back = glue.IndexOf("guard.Units.Add(u);", StringComparison.Ordinal);
			Assert.That(back, Is.GreaterThan(glue.IndexOf("if (taken.Contains(u) || !unitsHangingAroundTheBase.Remove(u))", StringComparison.Ordinal)),
				"a lent unit that was not taken goes back to the guard");
			Assert.That(form, Is.GreaterThan(back), "before the squad is formed");
			Assert.That(glue, Does.Contain("if (!PushReinforceOn || order.AllIn || now < initialAttackDelay"), "an all-in order keeps its own rules");
			Assert.That(glue, Does.Contain("order.EngagedTotals(now, 5 * Info.TeamLeadCheckTicks)"), "the blob is the team's own reported squads");
			Assert.That(glue, Does.Contain("PushReinforceCA.RouteSafe(pushReinforceCells, group, blobValue, PassesRiskGate)"), "the bot's remembered threat");
			Assert.That(glue, Does.Contain("if (ArmyGuardLendOn && ArmyGuardPick(out guard))"), "the guard's spare units, as the guard lend computes them");
			Assert.That(glue.IndexOf("RemoveFromSquad(guard, u, keepLease: true);", StringComparison.Ordinal),
				Is.GreaterThan(glue.IndexOf("if (join != PushJoin.Join)", StringComparison.Ordinal)), "a refused join takes no unit out of the guard");
			Assert.That(glue, Does.Contain("RefineryLearn.Resolve(pushReinforceKnobs, PushReinforceCA.MinUnitsKnob, Info.TeamLeadJoinMinUnits, 2, 12)"));
		}

		[Test]
		public void TheRowIsOffInCodeAndArmedInTheYaml()
		{
			Assert.That(AblationIds.PushReinforce01, Is.EqualTo("push_reinforce_01"));
			Assert.That(PushReinforceCA.MinUnitsKnob, Is.EqualTo("push.reinforce_min_units"));
			Assert.That(new SquadManagerBotModuleCAInfo().PushReinforce, Is.False, "off in code");
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), @"\n\t\tPushReinforce: true\n").Count, Is.EqualTo(6), "the six generic squad managers");
		}
	}
}
