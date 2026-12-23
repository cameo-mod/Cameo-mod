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
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class FrontObjectiveDefenseTest
	{
		[Test]
		public void FixedSampleRetainsItsCoverAndNextSampleSeesTurretLoss()
		{
			var anchor = new CPos(24, 24);
			var remote = new CPos(40, 24);
			var buildings = ImmutableSortedDictionary<uint, DefenseCoveragePlanner.CoverBuilding>.Empty
				.Add(1, new(null, anchor, 0)).Add(2, new(null, remote, 0));
			var turrets = ImmutableSortedDictionary<uint, DefenseCoveragePlanner.CoverBuilding>.Empty
				.Add(3, new(null, anchor + new CVec(3, 0), 4));
			using var atSample = new DefenseCoveragePlanner.CoverSweep(buildings, [turrets], false);
			var next = turrets.Remove(3);
			using var afterLoss = new DefenseCoveragePlanner.CoverSweep(buildings, [next], false);

			List<CPos> Gaps(DefenseCoveragePlanner.CoverSweep sweep)
			{
				var result = new List<CPos>();
				var steps = 0;
				while (sweep.Step(null, gap => result.Add(gap.Cell)))
					Assert.That(++steps, Is.LessThan(20));

				Assert.That(sweep.Examined, Is.EqualTo(2));
				return result;
			}

			Assert.That(Gaps(atSample), Is.EqualTo(new[] { remote }));
			Assert.That(Gaps(afterLoss), Is.EqualTo(new[] { anchor, remote }));
		}

		[Test]
		public void OnlyPlannedLegalCellPlacesOnTheNextBoundedPass()
		{
			var planned = new CPos(3, 1);
			var domain = new[] { new PlaceAnywhereCA.Rect(1, 1, 3, 1) };
			var cursor = default(PlaceAnywhereCA.Cursor);
			var readyItem = new object();
			object released = null;
			var claimed = true;
			CPos? placed = null;
			for (var visit = 0; visit < 6; visit++)
			{
				// Simulate a planner refresh between grants. A live gap cannot recover the claim while this READY item is still at the head.
				claimed |= ExpansionPlannerBotModule.MayOfferFrontObjective(released, readyItem);
				var step = PlaceAnywhereCA.Scan(domain, cursor, 1, null, cell => !claimed && cell == planned);
				if (BaseBuilderQueueManagerCA.ReleaseObjectiveAfterPass(step, claimed))
				{
					Assert.That(visit, Is.EqualTo(2));
					claimed = false;
					released = readyItem;
					cursor = default;
					continue;
				}

				cursor = step.Next;
				if (step.Found is CPos cell)
				{
					placed = cell;
					break;
				}
			}

			Assert.That(claimed, Is.False);
			Assert.That(placed, Is.EqualTo(planned));
			Assert.That(ExpansionPlannerBotModule.MayOfferFrontObjective(released, new object()), Is.True);
		}

		[Test]
		public void NoLegalSpaceStaysReadyAndAChangedBuildingWakesTheOrdinaryPass()
		{
			var domain = new[] { new PlaceAnywhereCA.Rect(4, 6, 1, 1) };
			var first = PlaceAnywhereCA.Scan(domain, default, 1, null, _ => false);
			Assert.That(first.Complete, Is.True);
			Assert.That(first.Found, Is.Null);
			Assert.That(BaseBuilderQueueManagerCA.ReleaseObjectiveAfterPass(first, false), Is.False);
			Assert.That(BaseBuilderQueueManagerCA.ObjectiveRetryDue(101, 1600, 7, 7), Is.False);
			Assert.That(BaseBuilderQueueManagerCA.ObjectiveRetryDue(101, 1600, 8, 7), Is.True);
			Assert.That(BaseBuilderQueueManagerCA.ObjectiveRetryDue(1600, 1600, 7, 7), Is.True);
			var retry = PlaceAnywhereCA.Scan(domain, default, 1, null, _ => true);
			Assert.That(retry.Found, Is.EqualTo(new CPos(4, 6)));
		}

		[Test]
		public void ALogLineReadsTheObjectiveWithoutChangingThePlanner()
		{
			static string Source(string file, [System.Runtime.CompilerServices.CallerFilePath] string testPath = "") =>
				File.ReadAllText(Path.Combine(Path.GetDirectoryName(testPath), "..", file)).Replace("\r\n", "\n");

			var planner = Source("OpenRA.Mods.Cameo/Traits/BotModules/ExpansionPlannerBotModule.FrontObjectiveDefense.cs");
			var start = planner.IndexOf("bool IBotFrontDefenseObjectiveProvider.PeekFrontDefense(", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0));
			var peek = planner.Substring(start, planner.IndexOf("#endif", start, StringComparison.Ordinal) - start);
			foreach (var change in new[] { "PruneReleasedFrontDefences", "MayOfferFrontObjective", "RemoveWhere", ".Remove(", ".Add(", ".Clear(", "releasedFrontDefence = " })
				Assert.That(peek, Does.Not.Contain(change));

			// The prune changes state, so the log helpers call neither of the two reads that start with it.
			var logs = Source("OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.FrontObjectiveDefense.cs");
			Assert.That(logs, Does.Not.Contain("TryGetClaimedFrontDefense("));
			Assert.That(logs, Does.Not.Contain("TryGetFrontDefenseRequest("));
		}

		[Test]
		public void HeldReleasedHeadCountsAsAnInFlightStart()
		{
			var firstQueueHead = new object();
			Assert.That(ExpansionPlannerBotModule.MayOfferFrontObjective(firstQueueHead, firstQueueHead), Is.False);
			Assert.That(ExpansionPlannerBotModule.MayOfferFrontObjective(firstQueueHead, firstQueueHead, held: true), Is.True);
			Assert.That(BaseBuilderQueueManagerCA.HasPlannerTypeInFlight(true, 1), Is.True);
			Assert.That(BaseBuilderQueueManagerCA.HasPlannerTypeInFlight(false, 1), Is.True);
			Assert.That(BaseBuilderQueueManagerCA.HasPlannerTypeInFlight(false, 0), Is.False);
		}

		[Test]
		public void HeldDefenceTypeIsNotOfferedUntilSpaceBanEndsOrTheDomainChanges()
		{
			var bans = new Dictionary<string, (int Until, int Revision)>();
			bool Offered(int tick, int revision) =>
				!BaseBuilderQueueManagerCA.ObjectiveTypeBanActiveFor(bans, "turret", tick, revision)
				&& !BaseBuilderQueueManagerCA.HasPlannerTypeInFlight(false, 0);

			Assert.That(Offered(101, 7), Is.True, "without a write the next queue would be admitted");
			BaseBuilderQueueManagerCA.RecordObjectiveTypeBan(bans, "turret", 3100, 7);
			Assert.That(Offered(101, 7), Is.False);
			Assert.That(Offered(3099, 7), Is.False);
			Assert.That(Offered(3100, 7), Is.True);
			Assert.That(Offered(101, 8), Is.True);

			// Pin the real exhausted-head branch to the same write exercised above.
			// Deleting the production write must fail this fixture too.
			var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.PlaceAnywhere01.cs"));
			var start = source.IndexOf("if (pass.ObjectiveReleased && step.Complete && step.Found == null)", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0));
			var end = source.IndexOf("return (null, false);", start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start));
			Assert.That(source.Substring(start, end - start), Does.Contain("RecordObjectiveTypeBan(objectiveTypeBans, item.Item,"));
			Assert.That(source, Does.Contain("ObjectiveTypeBanActiveFor(objectiveTypeBans, item, world.WorldTick, ObjectiveBuildingRevision())"));
		}

		[Test]
		public void OwnBuildingChangeRetriesHeldHeadBeforeAnotherSameTypeStart()
		{
			var own = new object();
			var revisions = new BaseBuilderQueueManagerCA.ObjectiveRevisionBook<object>();
			var before = revisions.For(own);
			var bans = new Dictionary<string, (int Until, int Revision)>();
			BaseBuilderQueueManagerCA.RecordObjectiveTypeBan(bans, "turret", 3100, before);
			revisions.Changed(own, true);
			Assert.That(BaseBuilderQueueManagerCA.ObjectiveRetryDue(101, 1600, revisions.For(own), before), Is.True, "the held head may retry");
			Assert.That(BaseBuilderQueueManagerCA.ObjectiveTypeBanActiveFor(bans, "turret", 101, revisions.For(own)), Is.False, "the timed ban lifted");
			Assert.That(BaseBuilderQueueManagerCA.HasPlannerTypeInFlight(false, 1), Is.True, "the held head still blocks the next same-type start");
			Assert.That(BaseBuilderQueueManagerCA.HasPlannerTypeInFlight(false, 0), Is.False, "other types remain available, and this type reopens after the head leaves");

			var builder = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs"));
			Assert.That(builder, Does.Contain("if (ObjectiveDefenceTypeHeld(item))"));
			Assert.That(builder, Does.Contain("cover.HeldReleasedFrontDefenses(item) > 0"));
			var manager = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs"));
			Assert.That(manager, Does.Contain("if (item != null && baseBuilder.ObjectiveDefenceTypeHeld(item.Name))"));
			var pipeline = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs"));
			Assert.That(pipeline, Does.Contain("if (baseBuilder.ObjectiveDefenceTypeHeld(item.Name))"));
		}

		[Test]
		public void OnlyOwnBuildingOrProviderEventsAdvanceTheRetryRevision()
		{
			var own = new object();
			var enemy = new object();
			var ally = new object();
			var neutral = new object();
			var revisions = new BaseBuilderQueueManagerCA.ObjectiveRevisionBook<object>();
			revisions.Changed(own, true);
			var banRevision = revisions.For(own);
			var bans = new Dictionary<string, (int Until, int Revision)>();
			BaseBuilderQueueManagerCA.RecordObjectiveTypeBan(bans, "turret", 3100, banRevision);
			foreach (var other in new[] { enemy, ally, neutral })
			{
				revisions.Changed(other, true);
				Assert.That(BaseBuilderQueueManagerCA.ObjectiveTypeBanActiveFor(bans, "turret", 101, revisions.For(own)), Is.True);
			}

			revisions.Changed(own, false);
			Assert.That(BaseBuilderQueueManagerCA.ObjectiveTypeBanActiveFor(bans, "turret", 101, revisions.For(own)), Is.True);
			revisions.Changed(own, true);
			Assert.That(BaseBuilderQueueManagerCA.ObjectiveTypeBanActiveFor(bans, "turret", 101, revisions.For(own)), Is.False);

			var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.PlaceAnywhere01.cs"));
			Assert.That(source, Does.Contain("revisions.Changed(actor.Owner,"));
			Assert.That(source, Does.Contain("RevisionFor(player)"));
		}

		[TestCase(1)]
		[TestCase(2)]
		public void RefineryFootprintAndGapLeaveRoomForACoveringDefence(int gap)
		{
			var anchor = new CPos(24, 24);
			const int Range = 7;
			var footprint = from y in Enumerable.Range(-1, 3)
				from x in Enumerable.Range(-1, 3)
				select anchor + new CVec(x, y);
			var blocked = BuildingGapRule.BufferCells(footprint, gap);
			var covering = anchor + new CVec(gap + 2, 0);
			var cells = (from y in Enumerable.Range(-Range, 2 * Range + 1)
						 from x in Enumerable.Range(-Range, 2 * Range + 1)
						 let squared = x * x + y * y
						 where squared <= Range * Range
						 orderby squared
						 select (Cell: anchor + new CVec(x, y), Ring: (int)Math.Ceiling(Math.Sqrt(squared))))
				.ToArray();

			if (gap == 2)
				Assert.That(cells.Take(32).All(c => blocked.Contains(c.Cell)), Is.True);

			var start = -1;
			var calls = 0;
			var actual = DefenseCoveragePlanner.SelectObjectiveSite(anchor, Range, 32, min =>
			{
				start = min;
				return cells.Where(c => c.Ring >= min).Select(c => c.Cell);
			}, cell => !blocked.Contains(cell), cell =>
			{
				Assert.That(blocked.Contains(cell), Is.False);
				calls++;
				return cell == covering;
			});

			Assert.That(start, Is.EqualTo(gap + 2));
			Assert.That(actual, Is.EqualTo(covering));
			Assert.That(calls, Is.InRange(1, 32));
		}
	}
}
