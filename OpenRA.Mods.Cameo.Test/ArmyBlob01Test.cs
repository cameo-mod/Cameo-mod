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
	/// <summary>ARMY-BLOB-01 (F1, FIX_PLAN_20261209B_01). F1a: a garrisoned civilian building is the team target last, or first when it blocks the push.</summary>
	[TestFixture]
	public sealed class ArmyBlob01Test
	{
		static WPos Cell(int x, int y) => new(x * 1024 + 512, y * 1024 + 512, 0);

		[Test]
		public void SegmentDistanceIsMeasuredToTheNearestPointOfTheLine()
		{
			var d = TeamLeadCivilian.SegmentDistSq(Cell(0, 0), Cell(10, 0), Cell(5, 3), out var along);
			Assert.That(d, Is.EqualTo(3L * 1024 * 3 * 1024));
			Assert.That(along, Is.EqualTo(500));

			// Behind home: the distance is to home itself, along 0.
			d = TeamLeadCivilian.SegmentDistSq(Cell(0, 0), Cell(10, 0), Cell(-4, 3), out along);
			Assert.That(d, Is.EqualTo(25L * 1024 * 1024));
			Assert.That(along, Is.EqualTo(0));

			// Home and target on one cell.
			d = TeamLeadCivilian.SegmentDistSq(Cell(2, 2), Cell(2, 2), Cell(2, 5), out along);
			Assert.That(d, Is.EqualTo(9L * 1024 * 1024));
		}

		[Test]
		public void TheBuildingThePushMeetsFirstBlocksAndOneOffTheLineDoesNot()
		{
			var home = Cell(0, 0);
			var target = Cell(40, 0);
			var candidates = new (uint Id, WPos Pos)[]
			{
				(5, Cell(30, 4)),  // on the line, late
				(6, Cell(12, -6)), // on the line, early: blocks first
				(7, Cell(20, 9)),  // 9 cells off: out of reach 7
			};

			Assert.That(TeamLeadCivilian.PickBlocking(home, target, candidates, 7), Is.EqualTo(1));
			Assert.That(TeamLeadCivilian.PickBlocking(home, target, new[] { candidates[2] }, 7), Is.EqualTo(-1));
			Assert.That(TeamLeadCivilian.PickBlocking(home, target, new[] { candidates[2] }, 9), Is.EqualTo(0), "the reach is the parameter");
			Assert.That(TeamLeadCivilian.PickBlocking(home, target, Array.Empty<(uint, WPos)>(), 7), Is.EqualTo(-1));
		}

		[Test]
		public void TiesAlongTheLineGoToTheLowerId()
		{
			var candidates = new (uint Id, WPos Pos)[] { (9, Cell(10, 2)), (4, Cell(10, -2)) };
			Assert.That(TeamLeadCivilian.PickBlocking(Cell(0, 0), Cell(20, 0), candidates, 7), Is.EqualTo(1));
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Bots = "mods/CA/Traits/BotModules/";

		[Test]
		public void F1aIsOffInCodeArmedInTheSixGenericBlocksAndWrapsEveryOrderPick()
		{
			Assert.That(AblationIds.TeamLeadCivilianLast, Is.EqualTo("tl_civilian_last"));
			Assert.That(Source(Bots + "SquadManagerBotModuleCAInfo.ArmyBlob.cs"), Does.Contain("public readonly bool TeamLeadCivilianLast = false;"));
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), @"\n\t\tTeamLeadCivilianLast: true\n").Count, Is.EqualTo(6), "armed in the six generic blocks, not in classic");

			var blob = Source(Bots + "SquadManagerBotModuleCA.ArmyBlob.cs");
			Assert.That(blob, Does.Contain("internal bool TeamLeadCivilianLastOn => TeamLeadOn && Info.TeamLeadCivilianLast && !ablateTlCivilianLast.Off(Player, AblationIds.TeamLeadCivilianLast);"));
			Assert.That(blob, Does.Contain("if (!TeamLeadCivilianLastOn)\n\t\t\t\treturn TeamLeadPickTarget(from, now, out target, out actorId);"), "off = the old pick, unchanged");
			Assert.That(blob, Does.Contain("tlCivilianSkip = true;\n\t\t\ttry\n\t\t\t{\n\t\t\t\tfound = TeamLeadPickTarget(from, now, out target, out actorId);\n\t\t\t}\n\t\t\tfinally\n\t\t\t{\n\t\t\t\ttlCivilianSkip = false;\n\t\t\t}"));
			Assert.That(blob, Does.Contain("info.HasTraitInfo<ChangeOwnerOnGarrisonerInfo>()"));

			// Every order pick goes through the wrapper; the old pick keeps its text.
			var lead = Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			Assert.That(lead, Does.Contain("var picked = TeamLeadPickOrderTarget(home, now, out var target, out var targetId);"));
			Assert.That(lead, Does.Contain("if (!TeamLeadPickOrderTarget(AggTeamHomePos(), now, out var target, out var targetId))"));
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.Pipeline02.cs"), Does.Contain("var picked = TeamLeadPickOrderTarget(order.Target, now, out var target, out var targetId);"));
			Assert.That(lead, Does.Contain("bool TeamLeadPickTarget(WPos from, int now, out WPos target, out uint actorId)"));

			// The first pass skips civilians in every tier and hunts nowhere.
			Assert.That(lead, Does.Contain("!a.CanBeViewedByPlayer(Player) || TlCivilianSkipped(a))"), "focus tier, seen buildings");
			Assert.That(lead, Does.Contain("fa.Info.HasTraitInfo<LineBuildInfo>() || TlCivilianSkipped(fa))"), "focus tier, remembered buildings");
			var sm = Source(Bots + "SquadManagerBotModuleCA.cs");
			Assert.That(Regex.Matches(sm, @"if \(tlCivilianSkip\)\n\t\t\t\tunits = units\.Where\(a => !TlCivilianSkipped\(a\)\)\.ToList\(\);").Count, Is.EqualTo(2), "visible tier, both FindClosestEnemy forms the pick uses");
			Assert.That(sm, Does.Contain("&& !TlCivilianSkipped(fa))"), "frozen tier");
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.Stalemate01.cs"), Does.Contain("if (tlCivilianSkip)\n\t\t\t\treturn null;"), "no hunt cell in the first pass");
		}
	}
}
