using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class DefenseLaneCrawlIntegrationTest
	{
		static string Logic(string suffix) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source",
			"mods", "CA", "Traits", "BotModules", "BotModuleLogic", "BaseBuilderQueueManagerCA" + suffix + ".cs")).Replace("\r\n", "\n");

		[TestCase(FootprintCellType.Occupied)]
		[TestCase(FootprintCellType.OccupiedPassable)]
		[TestCase(FootprintCellType.OccupiedUntargetable)]
		[TestCase(FootprintCellType.OccupiedPassableTransitOnly)]
		public void APlannedTailBlocksOnlyTheOverlappingVariant(FootprintCellType tail)
		{
			var origin = new CPos(7, 9);
			var shape = new Dictionary<CVec, FootprintCellType>
			{
				[new CVec(0, 0)] = FootprintCellType.Occupied,
				[new CVec(1, 0)] = FootprintCellType.Empty,
				[new CVec(2, 0)] = tail
			}.ToFrozenDictionary();
			var plan = new HashSet<CPos> { new CPos(8, 9) };
			Assert.That(BaseBuilderBotModuleCA.OverlapsCrawlPlan(plan, shape, origin), Is.False);
			plan.Add(new CPos(9, 9));
			Assert.That(BaseBuilderBotModuleCA.OverlapsCrawlPlan(plan, shape, origin), Is.True);
			Assert.That(BaseBuilderBotModuleCA.OverlapsCrawlPlan(plan, shape, new CPos(7, 8)), Is.False);
			plan.Clear();
			Assert.That(BaseBuilderBotModuleCA.OverlapsCrawlPlan(plan, shape, origin), Is.False);
		}

		[Test]
		public void ATemporaryExclusionSurvivesYieldButCannotProveSaturation()
		{
			var rects = new[] { new PlaceAnywhereCA.Rect(4, 5, 2, 1) };
			var seen = new HashSet<CPos>();
			var plan = new HashSet<CPos> { new CPos(4, 5) };
			var rejected = false;
			bool Legal(CPos cell)
			{
				if (cell.X != 4)
					return false;

				rejected |= plan.Contains(cell);
				return !plan.Contains(cell);
			}

			var first = PlaceAnywhereCA.Scan(rects, default, 1, seen, Legal);
			Assert.That(rejected, Is.True);
			Assert.That(BaseBuilderQueueManagerCA.RestartAfterCrawlMask(first, true, rejected), Is.False);
			plan.Clear();
			var end = PlaceAnywhereCA.Scan(rects, first.Next, 1, seen, Legal);
			Assert.That(BaseBuilderQueueManagerCA.RestartAfterCrawlMask(end, true, rejected), Is.True);
			Assert.That(BaseBuilderQueueManagerCA.RestartAfterCrawlMask(end, false, rejected), Is.False);
			Assert.That(BaseBuilderQueueManagerCA.RestartAfterCrawlMask(end, true, false), Is.False);
			seen.Clear();
			rejected = false;
			var retry = PlaceAnywhereCA.Scan(rects, default, 1, seen, Legal);
			Assert.That(retry.Found, Is.EqualTo(new CPos(4, 5)));
			Assert.That(BaseBuilderQueueManagerCA.RestartAfterCrawlMask(retry, true, rejected), Is.False);
		}

		[Test]
		public void DeferredPlacementRechecksBeforeFailureOrCredit()
		{
			var manager = Logic("");
			Assert.That(Logic(".PerfBbLaneC"), Does.Contain("BeginDefenseMask(entry.Type, info);"));
			Assert.That(Logic(".PerfBbLaneB"), Does.Contain("BeginDefenseMask(search.Type, info);"));
			var start = manager.IndexOf("bool FinishReadyPlacement(", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0));
			var finish = manager[start..];
			Assert.That(finish, Does.Contain("type == BuildingType.Defense && !defenseMaskActive"));
			var veto = finish.IndexOf("if (location == null && defenseMaskActive && defenseCrawlRejected)", StringComparison.Ordinal);
			Assert.That(veto, Is.GreaterThanOrEqualTo(0));
			Assert.That(finish.IndexOf("PlaceAnywhereCA.MayCancel(", StringComparison.Ordinal), Is.GreaterThan(veto));
			// PT1220 REFSCAN: a non-objective whole-area final winner is not re-read (reviewed trade-off).
			var last = finish.IndexOf("if ((objectivePlacement || !placeAnywhereFinalWinner) && defenseMaskActive\n\t\t\t\t\t&& DefenseWinnerMasked(", StringComparison.Ordinal);
			Assert.That(last, Is.GreaterThan(veto));
			Assert.That(finish.IndexOf("NotifyPlacement(currentBuilding.Item", StringComparison.Ordinal), Is.GreaterThan(last));
		}
	}
}
