#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// SIG-FIGHT-01: the outcome signal of the engage line (army.engage_line_permille). A wave credits the line only when the line decided it, the sign is the value trade, and the
	/// signal is held in code: the rows are written, nothing is handed to the exposure record until the hold is lifted by a reviewed patch.
	/// </summary>
	[TestFixture]
	public sealed class SigFight01Test
	{
		const string Bots = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string part) => Regex.Matches(text, Regex.Escape(part)).Count;

		// own, enemy, line, decided. The higher line is line x 1500 / 1000 (1500 -> 2250, 1001 -> 1501).
		[TestCase(2000, 1000, 1500, true, TestName = "passed the line, not the higher one")]
		[TestCase(1500, 1000, 1500, true, TestName = "exactly on the line")]
		[TestCase(2250, 1000, 1500, false, TestName = "exactly on the higher line: the line did not decide")]
		[TestCase(5000, 1000, 1500, false, TestName = "far above: the line did not decide")]
		[TestCase(1400, 1000, 1500, false, TestName = "below the line: no wave")]
		[TestCase(2000, 0, 1500, false, TestName = "nothing observed: the line did not act")]
		[TestCase(2000, 1000, 0, false, TestName = "an inert line")]
		[TestCase(1500, 1000, 1001, true, TestName = "the higher line is rounded down: 1500 is below 1501")]
		[TestCase(1501, 1000, 1001, false, TestName = "the higher line is rounded down: 1501 passes it")]
		public void TheLineIsCreditedOnlyWhenItDecidedTheWave(long own, long enemy, int line, bool decided)
		{
			Assert.That(SquadManagerBotModuleCA.FightLineDecided(own, enemy, line), Is.EqualTo(decided));
		}

		// contact, sent, lost, killed, sign (+1 raise the line, -1 lower it, 0 no vote)
		[TestCase(true, 1000, 600, 400, 1, TestName = "lost more than it killed: raise")]
		[TestCase(true, 1000, 300, 900, -1, TestName = "killed more than it lost: lower")]
		[TestCase(true, 1000, 1000, 5000, -1, TestName = "a wiped wave that killed more still votes lower: own value lost is counted against the kills")]
		[TestCase(true, 1000, 500, 500, 0, TestName = "an even trade")]
		[TestCase(true, 1000, 0, 0, 0, TestName = "contact without a loss or a kill")]
		[TestCase(false, 1000, 600, 400, 0, TestName = "no contact")]
		[TestCase(true, 0, 0, 0, 0, TestName = "nothing sent")]
		[TestCase(true, 1000, 1200, 0, 0, TestName = "lost more than was sent cannot be")]
		[TestCase(true, 1000, -1, 0, 0, TestName = "a negative loss cannot be")]
		[TestCase(true, 1000, 0, -1, 0, TestName = "a negative kill cannot be")]
		public void TheSignIsTheValueTrade(bool contact, long sent, long lost, long killed, int sign)
		{
			Assert.That(SquadManagerBotModuleCA.FightTradeSign(contact, sent, lost, killed), Is.EqualTo(sign));
		}

		[Test]
		public void TheSignalIsHeldAndTheKeyIsTheEngageLine()
		{
			Assert.That(SquadManagerBotModuleCA.FightSignalHeld, Is.True, "lifted only by a reviewed patch, after the registry freeze of rank 101 is in");
			Assert.That(SquadManagerBotModuleCA.FightNearPermille, Is.EqualTo(1500));
			var credit = Source(Bots + "SquadManagerBotModuleCA.FightCredit.cs");
			Assert.That(credit, Does.Contain("ICollection<LearnSignal> target = FightSignalHeld ? fightHeld : into;"));
			Assert.That(Count(credit, "into"), Is.EqualTo(2), "the parameter and the one hand-over behind the hold");
			Assert.That(credit, Does.Contain("fightChannel ??= fightProof.Register(EngageQuote.LineKnob, 3);"));
			Assert.That(credit, Does.Contain(".Bool(\"held\", FightSignalHeld)"));

			// a wave that flees, breaks off or is wiped is a finished sample; only an unknown end is censored, and every row names its end
			Assert.That(credit, Does.Contain("FightFinish(FightTrade(), \"left\");"));
			Assert.That(Count(credit, "FightFinish(FightTrade(), \"order\");"), Is.EqualTo(2));
			Assert.That(credit, Does.Contain("FightFinish(FightTrade(), fightLiving.Count == 0 ? \"wiped\" : \"window\");"));
			Assert.That(Count(credit, ", false);"), Is.EqualTo(4), "seat, check, member, and a second group starting on the same order");
			Assert.That(credit, Does.Contain("if (start && fightGroup != squad)\n\t\t\t\t\tFightFinish(0, \"depart\", false);"));
			// the row of a fight open at the end is written in the log's finish step; the game-end collect runs after the log is closed
			Assert.That(credit, Does.Contain("void IBotDecisionFinalRows.WriteFinalRows(IBotDecisionSink sink, int tick)\n\t\t{\n"
				+ "\t\t\tif (IsTraitDisabled || fightGroup == null || sink?.Enabled != true)\n\t\t\t\treturn;"));
			Assert.That(credit, Does.Contain("sink.Commit(FightLine(fightSeq, \"censored\", \"game_over\", 0, fightSent, fightLost, fightKilled,"));
			Assert.That(Count(credit, "game_over"), Is.EqualTo(1));
			Assert.That(credit, Does.Contain("var reason = !known ? \"censored\" : sign > 0 ? \"raise\" : sign < 0 ? \"lower\" : fightContact ? \"even\" : \"no_contact\";"));
			Assert.That(credit, Does.Contain(".Str(\"end\", end)").And.Contain(".Int(\"age\", age)"));
			Assert.That(credit, Does.Contain("if (FireEnemyHit(e))\n\t\t\t{\n\t\t\t\tfightContact = true;\n\t\t\t\tfightLost += life.Cost;\n\t\t\t}\n\n\t\t\tfightLiving.Remove(self.ActorID);"),
				"an own loss counts when an enemy fired, seen or not; any other death is no fight");
			Assert.That(credit, Does.StartWith("#region").And.Contain("\n#if CAMEO_DEV_LOGGING\n").And.EndWith("#endif\n"), "the whole file is DEV only");
		}

		[Test]
		public void TheHooksOnlyObserve()
		{
			var blob = Source(Bots + "SquadManagerBotModuleCA.ArmyBlob.cs");
			Assert.That(blob, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\t// SIG-FIGHT-01 (DEV): what this test read, for the outcome credit of the line. Observation only.\n"
				+ "\t\t\tFightAccept(order, blobValue, enemy, line);\n#endif\n\t\t\tif (EngageQuote.Engage(blobValue, enemy, line))\n\t\t\t\treturn false;"));

			var sync = Source(Bots + "SquadManagerBotModuleCA.TeamPushSync.cs");
			Assert.That(sync, Does.Contain("\t\t\tif (fightGroup != null)\n\t\t\t\tFightCheck();\n#endif\n"));
			Assert.That(sync, Does.Contain("\t\t\t\tFightGate(order, seats, units, value);\n\t\t\t}\n#endif\n"));
			Assert.That(sync, Does.Contain("\t\t\tWaveDepart(order, going, atStart);\n\t\t\tFightDepart(order, going, atStart);\n"));

			var wave = Source(Bots + "SquadManagerBotModuleCA.WaveCredit.cs");
			Assert.That(Count(wave, "FightDamaged(self, e);") + Count(wave, "FightKilled(self, e);") + Count(wave, "FightApplied(self, damaged, e);"), Is.EqualTo(3));

			var cycling = Source(Bots + "SquadManagerBotModuleCA.Cycling.cs");
			Assert.That(Count(cycling, "FightCollect(end, into);"), Is.EqualTo(1));
			Assert.That(cycling.IndexOf("FightCollect(end, into);", StringComparison.Ordinal),
				Is.LessThan(cycling.IndexOf("if (IsTraitDisabled || !Info.CyclingCounter", StringComparison.Ordinal)), "before the cycling knob's early return");

			// the credit file writes no order and no field of the team order
			var credit = Source(Bots + "SquadManagerBotModuleCA.FightCredit.cs");
			foreach (var banned in new[] { "new Order(", "SquadOrderDoor", "order.Retarget", "MarkAllIn", "ClearAllIn", ".Target =", "World.Actors" })
				Assert.That(credit, Does.Not.Contain(banned), banned);
		}
	}
}
#endif
