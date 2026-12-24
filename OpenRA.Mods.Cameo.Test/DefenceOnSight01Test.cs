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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>DEFENCE-ON-SIGHT-01: no early ground defence before the second refinery, unless an armed enemy was seen near or heading for the base, or the base was hit.</summary>
	[TestFixture]
	public sealed class DefenceOnSight01Test
	{
		const int Near = 28;

		static string Logic(string file) => Source("BotModuleLogic/" + file);

		static string Source(string file) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source/mods/CA/Traits/BotModules", file)).Replace("\r\n", "\n");

		static string Between(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), from);
			var end = text.IndexOf(to, start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), to);
			return text[start..end];
		}

		[Test]
		public void TheGateStartsClosedAndOneRefineryDoesNotOpenIt()
		{
			var gate = new DefenceSightGate();
			gate.NoteRefineries(0);
			gate.NoteRefineries(1);
			Assert.That(gate.IsClosed, Is.True);
			Assert.That(gate.Opened, Is.EqualTo(DefenceSightGate.Reason.Closed));
		}

		[Test]
		public void TheSecondRefineryOpensItAndLosingItDoesNotCloseItAgain()
		{
			var gate = new DefenceSightGate();
			gate.NoteRefineries(2);
			gate.NoteRefineries(1);
			gate.NoteRefineries(0);
			Assert.That(gate.IsClosed, Is.False);
			Assert.That(gate.Opened, Is.EqualTo(DefenceSightGate.Reason.SecondRefinery));
		}

		[Test]
		public void AnArmedEnemySeenNearAYardOpensItAtOnce()
		{
			var gate = new DefenceSightGate();
			gate.NoteSeen(1, 100, Near + 1, Near);
			Assert.That(gate.IsClosed, Is.True, "one look from outside the near radius says nothing about its way");
			gate.NoteSeen(1, 101, Near, Near);
			Assert.That(gate.Opened, Is.EqualTo(DefenceSightGate.Reason.SeenNear));
		}

		[Test]
		public void AnEnemyThatComesAQuarterRadiusCloserIsHeadingForTheBase()
		{
			Assert.That(DefenceSightGate.WatchCells(Near), Is.EqualTo(56));
			Assert.That(DefenceSightGate.ClosingCells(Near), Is.EqualTo(7));

			var gate = new DefenceSightGate();
			gate.NoteSeen(1, 100, 50, Near);
			gate.NoteSeen(1, 100, 44, Near);
			Assert.That(gate.IsClosed, Is.True, "six cells are not enough");
			gate.NoteSeen(1, 100, 43, Near);
			Assert.That(gate.Opened, Is.EqualTo(DefenceSightGate.Reason.SeenHeading));
		}

		[Test]
		public void AnEnemyThatStandsLeavesOrStaysFarDoesNotOpenIt()
		{
			var gate = new DefenceSightGate();
			gate.NoteSeen(1, 100, 40, Near);
			gate.NoteSeen(1, 100, 40, Near);
			gate.NoteSeen(1, 100, 48, Near);
			gate.NoteSeen(1, 101, 90, Near);
			gate.NoteSeen(1, 101, 60, Near);
			Assert.That(gate.IsClosed, Is.True);

			// The way is measured from the farthest look, so one that turned round counts from there.
			gate.NoteSeen(1, 100, 41, Near);
			Assert.That(gate.Opened, Is.EqualTo(DefenceSightGate.Reason.SeenHeading));
		}

		[Test]
		public void TwoEnemiesAndTwoYardsAreMeasuredApart()
		{
			var gate = new DefenceSightGate();
			gate.NoteSeen(1, 100, 50, Near);
			gate.NoteSeen(1, 101, 40, Near);
			gate.NoteSeen(2, 100, 35, Near);
			Assert.That(gate.IsClosed, Is.True);
		}

		[Test]
		public void AHitOnTheBaseOpensItAHitOnAFarBuildingDoesNot()
		{
			var gate = new DefenceSightGate();
			gate.NoteHit(Near + 1, Near);
			Assert.That(gate.IsClosed, Is.True);
			gate.NoteHit(0, Near);
			Assert.That(gate.Opened, Is.EqualTo(DefenceSightGate.Reason.BaseHit));
		}

		[Test]
		public void TheFirstReasonStays()
		{
			var gate = new DefenceSightGate();
			gate.NoteHit(3, Near);
			gate.NoteRefineries(2);
			gate.NoteSeen(1, 100, 1, Near);
			Assert.That(gate.Opened, Is.EqualTo(DefenceSightGate.Reason.BaseHit));
		}

		[TestCase(true, false, 0, true)]
		[TestCase(true, false, 2, true)]
		[TestCase(true, true, 0, false)] // the turtle's one
		[TestCase(true, true, 1, true)]
		[TestCase(false, false, 0, false)]
		[TestCase(false, true, 3, false)]
		public void OnlyATurtleMayStartOneWhileTheGateIsClosed(bool closed, bool turtle, int have, bool held)
		{
			Assert.That(DefenceSightGate.Holds(closed, turtle, have), Is.EqualTo(held));
		}

		[Test]
		public void TheRowIsOffInCodeAndItsHoldReachesS4S9AndS10()
		{
			var module = Source("BaseBuilderBotModuleCA.cs");
			Assert.That(module, Does.Contain("public readonly bool DefenceOnSight = false;"));
			Assert.That(module, Does.Contain("DefenceSightLook();"));
			Assert.That(module, Does.Contain("if (!self.Info.HasTraitInfo<BuildingInfo>())\n\t\t\t\treturn;\n\n\t\t\tDefenceSightHit(self);"), "own buildings only, after the enemy test");

			var defence = Logic("BaseBuilderQueueManagerCA.Pipeline01Defence.cs");
			Assert.That(Between(defence, "bool EarlyDefenceWanted()", "int EarlyDefenceHave()"), Does.Contain("&& !EarlyDefenceUnseen();"), "S4 and the anti-rush bias");
			Assert.That(Between(defence, "bool PipelineStageAdmits(", "switch (candidate.Stage)"), Does.Contain("if (DefenceUnseen(candidate))\n\t\t\t\treturn false;"), "S9 and S10");

			var row = Logic("BaseBuilderQueueManagerCA.DefenceOnSight01.cs");
			Assert.That(row, Does.Contain("candidate.Stage is BaseBuildStage.S9ExtraDefence or BaseBuildStage.S10Fractions && baseBuilder.DefenceSightClosed"));
			Assert.That(row, Does.Contain("IsArmedDefenceInfo(info) && IsGroundDefence(info)"), "anti-air keeps its own seen-aircraft gate");
		}

		[Test]
		public void TheLookReadsOnlyWhatThePlayerSees()
		{
			var wiring = Source("BaseBuilderBotModuleCA.DefenceOnSight01.cs");
			Assert.That(wiring, Does.Contain("|| !a.Info.HasTraitInfo<AttackBaseInfo>() || !a.CanBeViewedByPlayer(player))"));
			Assert.That(wiring, Does.Contain("internal bool DefenceSightClosed => defenceSight.IsClosed && DefenceOnSightArmed;"), "row off = no hold");
			Assert.That(wiring, Does.Not.Contain("world.Actors"));
			Assert.That(wiring, Does.Not.Contain("HasActiveThreat"), "a hit on a scout far away is no threat to the base");
		}
	}
}
