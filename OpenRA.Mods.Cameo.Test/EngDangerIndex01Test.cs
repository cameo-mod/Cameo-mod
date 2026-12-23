#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// ENG-CAPTURE-PERF-01 (ENG_CAPTURE_PERF_01_FABLE_01): the build 2 smoke showed 17 engineer visits at or over 5 ms, paid in one world scan per new cell of the
	// safe-route search. The per-tick list must give the scan's numbers exactly, so the index is checked here against the plain formula of
	// World.FindActorsInCircle (2D distance <= radius) and Danger (weight = max(0, radius - 3D distance)). World-free.
	[TestFixture]
	public sealed class EngDangerIndex01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const int Radius = 8192;

		static List<(int Id, WPos Pos)> Items()
		{
			// Positions on both sides of the origin, on bin borders, exactly on the circle, and above the ground.
			var items = new List<(int, WPos)>();
			var id = 0;
			for (var x = -3; x <= 6; x++)
				for (var y = -3; y <= 6; y++)
					items.Add((id++, new WPos(x * 4096 + (x * y % 5) * 300, y * 4096 - (x + y) % 3 * 500, (x + y) % 4 == 0 ? 1024 : 0)));

			items.Add((id++, new WPos(Radius, 0, 0)));
			items.Add((id++, new WPos(-Radius, 0, 0)));
			items.Add((id++, new WPos(0, Radius + 1, 0)));
			items.Add((id, new WPos(-1, -1, 0)));
			return items;
		}

		static EngineerDangerIndex<int> Index(List<(int Id, WPos Pos)> items)
		{
			var index = new EngineerDangerIndex<int>();
			index.Reset(Radius);
			foreach (var (id, pos) in items)
				index.Add(id, pos);

			return index;
		}

		static long ScanSum(List<(int Id, WPos Pos)> items, WPos centre, Func<int, bool> counts) =>
			items.Where(i => (i.Pos - centre).HorizontalLengthSquared <= (long)Radius * Radius && counts(i.Id))
				.Sum(i => (long)Math.Max(0, Radius - (centre - i.Pos).Length));

		static IEnumerable<WPos> Centres()
		{
			for (var x = -2; x <= 5; x++)
				for (var y = -2; y <= 5; y++)
					yield return new WPos(x * 5000 + 512, y * 5000 + 512, 0);

			yield return WPos.Zero;
		}

		[Test]
		public void TheSumIsTheScanSumForEveryCentre()
		{
			var items = Items();
			var index = Index(items);
			Assert.That(index.Count, Is.EqualTo(items.Count));
			foreach (var centre in Centres())
				Assert.That(index.Sum(centre, Radius, 0, static (_, _) => true), Is.EqualTo(ScanSum(items, centre, _ => true)), $"centre {centre}");
		}

		[Test]
		public void TheQueryTestRunsPerItemWithItsArgument()
		{
			var items = Items();
			var index = Index(items);
			foreach (var centre in Centres())
			{
				Assert.That(index.Sum(centre, Radius, 3, static (id, mod) => id % mod == 0), Is.EqualTo(ScanSum(items, centre, id => id % 3 == 0)), $"sum at {centre}");
				Assert.That(index.CountIn(centre, Radius, 3, static (id, mod) => id % mod == 0),
					Is.EqualTo(items.Count(i => (i.Pos - centre).HorizontalLengthSquared <= (long)Radius * Radius && i.Id % 3 == 0)), $"count at {centre}");
			}
		}

		[Test]
		public void AnItemExactlyOnTheCircleIsInsideAndOneStepFurtherIsNot()
		{
			var index = new EngineerDangerIndex<int>();
			index.Reset(Radius);
			index.Add(1, new WPos(Radius, 0, 0));
			index.Add(2, new WPos(0, Radius + 1, 0));
			Assert.That(index.CountIn(WPos.Zero, Radius, 0, static (_, _) => true), Is.EqualTo(1), "FindActorsInCircle uses <=");
			Assert.That(index.Sum(WPos.Zero, Radius, 0, static (_, _) => true), Is.Zero, "at the full radius the weight is 0");
		}

		[Test]
		public void ResetEmptiesTheIndexAndABinSizeOfZeroIsSafe()
		{
			var index = Index(Items());
			index.Reset(0);
			Assert.That(index.Count, Is.Zero);
			Assert.That(index.CountIn(WPos.Zero, 0, 0, static (_, _) => true), Is.Zero);
			index.Add(7, WPos.Zero);
			Assert.That(index.CountIn(WPos.Zero, 0, 0, static (_, _) => true), Is.EqualTo(1));
		}

		[Test]
		public void TheVisitBoundStopsOnlyANewCellAndOnlyWhenSet()
		{
			Assert.That(EngineerBotModule.VisitBudgetSpent(0, 999999, false), Is.False, "0 = no bound (the armed state of this patch)");
			Assert.That(EngineerBotModule.VisitBudgetSpent(100, 99, false), Is.False);
			Assert.That(EngineerBotModule.VisitBudgetSpent(100, 100, false), Is.True);
			Assert.That(EngineerBotModule.VisitBudgetSpent(100, 5000, true), Is.False, "a known cell never stops a search");
		}

		[Test]
		public void TheSwitchIsOffInCodeArmedInYamlAndTheOldScansStayBehindIt()
		{
			var e = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs");
			var index = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.DangerIndex01.cs");
			Assert.That(e, Does.Contain("public readonly bool DangerIndex = false;"));
			Assert.That(e, Does.Contain("public readonly int SafeRouteVisitBudget = 0;"));
			Assert.That(index, Does.Contain("bool DangerIndexOn => Info.DangerIndex && !ablateDangerIndex.Off(player, AblationIds.EngDangerIndex);"));
			Assert.That(AblationIds.EngDangerIndex, Is.EqualTo("er_danger_index"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("er_danger_index"));

			// Row off = the two world scans, word for word.
			Assert.That(e, Does.Contain("foreach (var u in world.FindActorsInCircle(center, Info.EnemyAvoidanceRadius))"));
			Assert.That(e, Does.Contain(": world.FindActorsInCircle(target.CenterPosition, Info.EnemyAvoidanceRadius)"));
			Assert.That(e.Split("if (DangerIndexOn)").Length - 1, Is.EqualTo(1));

			// The list holds what both scans test before the capturer matters; the capturer's tests stay in the query.
			Assert.That(index, Does.Contain("if (u.Info.HasTraitInfo<AttackBaseInfo>() && Judge(u, out var judged))\n\t\t\t\t\tdangerIndex.Add((u, judged), u.CenterPosition);"));
			Assert.That(index, Does.Contain("capturer.Owner.RelationshipWith(it.Judged) == PlayerRelationship.Enemy && capturer.IsTargetableBy(it.Unit);"));
			Assert.That(index, Does.Contain("a.Player.RelationshipWith(it.Judged) == PlayerRelationship.Enemy && a.Capturer.IsTargetableBy(it.Unit);"));
			Assert.That(index, Does.Contain("if (dangerIndexTick == world.WorldTick)\n\t\t\t\treturn dangerIndex;"), "built once per world tick");

			var player = MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes;
			var engineer = player.Single(n => n.Key == "EngineerBotModule").Value.Nodes;
			Assert.That(engineer.Single(n => n.Key == "DangerIndex").Value.Value, Is.EqualTo("true"));
			Assert.That(engineer.Any(n => n.Key == "SafeRouteVisitBudget"), Is.False, "the bound is not armed by this patch");
		}
	}
}
