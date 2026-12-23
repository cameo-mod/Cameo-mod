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
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// DEPOT-BEHIND-FRONT-01 (USER 12-22; row depot_behind_front_01): the one service depot stands just behind the front defences, never in front of the
	// line while a legal site behind it exists. Pure tests of the rule and source pins of the wiring.
	[TestFixture]
	public sealed class DepotBehindFront01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Logic = "mods/CA/Traits/BotModules/BotModuleLogic/";

		static readonly FrozenDictionary<CVec, FootprintCellType> ThreeByThree =
			(from x in Enumerable.Range(0, 3)
			 from y in Enumerable.Range(0, 3)
			 select new CVec(x, y)).ToDictionary(v => v, _ => FootprintCellType.Occupied).ToFrozenDictionary();

		static readonly CPos Home = new(10, 50);
		static readonly CPos Front = new(70, 50);

		static DepotSetbackCA.Line LineWith(int setback, params CPos[] defences) => DepotSetbackCA.Find(Home, Front, defences, setback).Value;

		// The smallest key wins, as in the crawl search: every site here is approachable, without recent losses and off the planned footprint.
		static CPos Chosen(in DepotSetbackCA.Line line, params CPos[] sites)
		{
			var l = line;
			return sites.OrderBy(cell => DepotSetbackCA.Merit(DepotSetbackCA.Behind(l, cell, ThreeByThree), 2,
				DepotSetbackCA.CellsBeyond(l, cell, ThreeByThree), DepotSetbackCA.DistanceSq(l, cell, new CVec(3, 3)), false, false)).First();
		}

		[Test]
		public void TheChosenSiteIsJustBehindTheDefenceLine()
		{
			var line = LineWith(3, new CPos(50, 49), new CPos(52, 52), new CPos(30, 50));
			Assert.That(line.Depth, Is.EqualTo(DepotSetbackCA.Depth(Home, Front - Home, new CPos(52, 52))), "the forward-most own defence is the line");
			Assert.That(line.Target, Is.EqualTo(new CPos(49, 52)), "setback cells behind it, along the axis");

			// in front of the line, on it, just behind it, far behind it
			var justBehind = new CPos(48, 51);
			Assert.That(Chosen(line, new CPos(60, 50), new CPos(50, 51), justBehind, new CPos(14, 50)), Is.EqualTo(justBehind));
			Assert.That(DepotSetbackCA.Behind(line, new CPos(50, 51), ThreeByThree), Is.False, "one tile on the line is not behind it");
			Assert.That(DepotSetbackCA.Behind(line, justBehind, ThreeByThree), Is.True);
		}

		[Test]
		public void TheSetbackIsClamped()
		{
			Assert.That(LineWith(0, new CPos(52, 50)).Target, Is.EqualTo(new CPos(51, 50)));
			Assert.That(LineWith(99, new CPos(52, 50)).Target, Is.EqualTo(new CPos(40, 50)));
			Assert.That(DepotSetbackCA.MinCells, Is.EqualTo(1));
			Assert.That(DepotSetbackCA.MaxCells, Is.EqualTo(12));
		}

		[Test]
		public void FlankAndRearDefencesDoNotMakeTheLine()
		{
			// sideways of the base (outside 45 degrees) and behind it
			var line = LineWith(3, new CPos(20, 90), new CPos(2, 50), new CPos(40, 50));
			Assert.That(line.Depth, Is.EqualTo(DepotSetbackCA.Depth(Home, Front - Home, new CPos(40, 50))));
		}

		[Test]
		public void WithNoDefenceTheFrontCellIsTheLine()
		{
			var line = LineWith(3);
			Assert.That(line.Depth, Is.EqualTo(DepotSetbackCA.Depth(Home, Front - Home, Front)));
			Assert.That(line.Target, Is.EqualTo(new CPos(67, 50)));
		}

		[Test]
		public void NoFrontNoRule()
		{
			Assert.That(DepotSetbackCA.Find(Home, null, [new CPos(40, 50)], 3), Is.Null);
			Assert.That(DepotSetbackCA.Find(Home, Home, [new CPos(40, 50)], 3), Is.Null);
		}

		[Test]
		public void WithNoLegalSiteBehindTheSiteClosestToTheLineWins()
		{
			var line = LineWith(3, new CPos(20, 50));
			var sites = new[] { new CPos(66, 50), new CPos(60, 58), new CPos(40, 50) };
			Assert.That(sites.Any(c => DepotSetbackCA.Behind(line, c, ThreeByThree)), Is.False);
			Assert.That(sites.Select(c => DepotSetbackCA.CellsBeyond(line, c, ThreeByThree)), Is.EqualTo(new[] { 48, 42, 22 }));
			Assert.That(Chosen(line, sites), Is.EqualTo(new CPos(40, 50)));

			// equally far beyond the line: the one nearer to the wanted spot
			Assert.That(Chosen(line, new CPos(40, 60), new CPos(40, 50)), Is.EqualTo(new CPos(40, 50)));
		}

		[Test]
		public void TheOrderOfTheKeys()
		{
			long Key(bool behind, int beyond, int distance, bool noAccess) => DepotSetbackCA.Merit(behind, 2, beyond, distance, false, noAccess);

			Assert.That(Key(true, 0, 9000, false), Is.LessThan(Key(false, 0, 1, false)), "behind beats in front of the line");
			Assert.That(Key(false, 40, 1, false), Is.LessThan(Key(true, 0, 1, true)), "a reachable site always beats an unreachable one");
			Assert.That(Key(true, 0, 1, true), Is.LessThan(Key(false, 0, 1, true)), "among unreachable ones the same order");
			Assert.That(Key(false, 1, 1000000, false), Is.LessThan(Key(false, 2, 0, false)), "closest to the line leads");
			Assert.That(DepotSetbackCA.Merit(false, 0, int.MaxValue, int.MaxValue, true, false), Is.LessThan(Key(true, 0, 0, true)), "no overflow into the access bit");
			Assert.That(DepotSetbackCA.Merit(true, 0, 0, 5, false, false), Is.EqualTo(Key(true, 0, 5, false)), "crawl progress does not order depot sites");
			Assert.That(DepotSetbackCA.Merit(true, 3, 0, 1, false, false), Is.EqualTo(long.MaxValue));
			Assert.That(DepotSetbackCA.Merit(false, 3, 0, 1, false, false), Is.EqualTo(long.MaxValue));
		}

		[Test]
		public void TheWiring()
		{
			var rank = Source(Logic + "BaseBuilderQueueManagerCA.CrawlNowaste.cs");
			Assert.That(rank, Does.Contain("pass.Setback = depot ? DepotSetbackLine(frame) : null;"), "the depot only");
			Assert.That(rank, Does.Contain("var planned = BaseBuilderBotModuleCA.CrawlFootprintBlocked(pass.SetbackPlan, shape, cell);"), "planned crawl cells are never preferred");
			// a behind-line site is ranked by place, not by crawl gain: a READY depot is never held back to wait for gain
			Assert.That(rank, Does.Contain("if (!refinery && pass.Setback == null && CrawlPlacementOrder.WaitForGain(pass.WaitForGain, ReadyWatchdogOn, deadline, best))"), "no hold");
			Assert.That(rank, Does.Contain("EngineLegal(cell, info, shape, queue.Actor)\n\t\t\t\t&& !baseBuilder.PlacementMasked(info.Name, cell)\n\t\t\t\t&& (!holdRank || SpaceGapOk(info, shape, cell));"),
				"reserved refinery sites are not legal");

			var part = Source(Logic + "BaseBuilderQueueManagerCA.DepotSetback.cs");
			Assert.That(part, Does.Contain("bool DepotBehindFrontOn => baseBuilder.DepotBehindFrontArmed && !ablateDepotBehindFront.Off(player, AblationIds.DepotBehindFront01);"));
			Assert.That(part, Does.Contain("RefineryLearn.Resolve(CrawlKnobs(), DepotSetbackCA.Knob, baseBuilder.Info.DepotSetbackCells,"), "learnable");
			Assert.That(part, Does.Not.Contain("QueueOrder").And.Not.Contain("Reserve"), "a site choice only");
			Assert.That(AblationIds.DepotBehindFront01, Is.EqualTo("depot_behind_front_01"));
			Assert.That(DepotSetbackCA.Knob, Is.EqualTo("bb.depot_setback_cells"));

			var info = new BaseBuilderBotModuleCAInfo();
			Assert.That(info.DepotBehindFront, Is.False, "code default off");
			Assert.That(info.DepotSetbackCells, Is.EqualTo(3));

			var ai = Source("packaging/ai.yaml");
			var generic = ai.IndexOf("BaseBuilderBotModuleCA@generic:", StringComparison.Ordinal);
			const string ArmLine = "\t\tDepotBehindFront: true\n";
			var arm = ai.IndexOf(ArmLine, StringComparison.Ordinal);
			Assert.That(arm, Is.GreaterThan(generic));
			Assert.That(ai.IndexOf(ArmLine, arm + ArmLine.Length, StringComparison.Ordinal), Is.EqualTo(-1), "armed once");
		}
	}
}
