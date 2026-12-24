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
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// L9 truth fields (DEV only, LEARN_READINESS_02_PLAN_ADDENDUM_01 section C gaps G4 and row 11). The writer reads the true world state so the bot's estimates can be scored
	// offline; these pins hold the record-only and DEV-only contract and the shape the scorer reads. Source-text pins (a world cannot run here).
	[TestFixture]
	public sealed class TruthFieldsL9Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Writer() => Source("mods/Cameo.Dev/TruthFieldsWriterDev.cs");

		[Test]
		public void TheWriterIsDevOnlyRegisteredAndHostOnly()
		{
			var writer = Writer();
			Assert.That(writer, Does.Contain("public sealed class TruthFieldsWriterDev : IWorldLoaded, ITick, IGameOver, INotifyActorDisposing"));
			Assert.That(writer, Does.Contain("if (!AiMatchLogWriter.Eligible(world.Type, world.IsReplay, world.IsLoadingGameSave, Game.IsHost))"), "host-only, no replay, as the sibling DEV writers");
			Assert.That(writer, Does.Contain("world.WorldActor.Trait<CameoLogHub>().Sink.Enabled"));
			Assert.That(writer, Does.Contain("new AiQueuedJsonlWriter(\"cameo-ai-truth-\""), "its own queued file: the player-event validator never sees these rows");
			Assert.That(Source("packaging/dev-logging.yaml"), Does.Contain("\tTruthFieldsWriterDev:"));
			Assert.That(Source("packaging/world.yaml"), Does.Not.Contain("TruthFieldsWriterDev"), "no release trait");
		}

		[Test]
		public void TheWriterNeverFeedsTheGame()
		{
			var writer = Writer();
			foreach (var forbidden in new[] { "IssueOrder", "world.IssueOrder", "ResolveOrder", "new Order(", "IBotTick", "IBotRespondToAttack", "Map.Uid", "Map.Title", "Map.Visibility" })
				Assert.That(writer, Does.Not.Contain(forbidden), forbidden);

			Assert.That(writer, Does.Contain("catch (Exception e)"), "fail closed");
		}

		[Test]
		public void EveryActorWalkGuardsOccupiesSpaceBeforeLocation()
		{
			var writer = Writer();
			var first = writer.IndexOf(".Location", StringComparison.Ordinal);
			var guard = writer.IndexOf("actor.OccupiesSpace == null", StringComparison.Ordinal);
			Assert.That(guard, Is.GreaterThan(0));
			Assert.That(first, Is.GreaterThan(guard), "PlayerActor and effect actors have no OccupiesSpace; Actor.Location throws on them");
			Assert.That(Count(writer, "actor.OccupiesSpace == null"), Is.GreaterThanOrEqualTo(3), "sample walk, anchor seed and contact walk");
		}

		[Test]
		public void TheRegionTruthUsesTheBotsOwnClassifierAndIndexSpace()
		{
			var writer = Writer();
			Assert.That(writer, Does.Contain("BotFogMemory.Classify(ai, 0, default, default, 0, masterInfo)"), "the same flags and value as the region memory");
			Assert.That(writer, Does.Contain("BotDefenceTest.IsStaticDefence("), "the one defence clause");
			Assert.That(writer, Does.Contain("var index = space.IndexOf(cell);"), "the memory's own index space");
			Assert.That(writer, Does.Contain("s.Master?.Situation?.Regions"), "the published region memory of a bot seat");
			Assert.That(writer, Does.Contain("AiMatchLogWriter.AppendBoolean(b, \"same_space\", same);"), "a memory row says whether it is in the truth's index space");
		}

		[Test]
		public void EveryCollectionAndRowIsBounded()
		{
			var writer = Writer();
			Assert.That(writer, Does.Contain("info.RegionRowCap"));
			Assert.That(writer, Does.Contain("info.GarrisonRowCap"));
			Assert.That(writer, Does.Contain("info.AnchorCap"));
			Assert.That(writer, Does.Contain("info.ContactRowsPerPair"));
			Assert.That(writer, Does.Contain("public readonly int RegionRowCap = 64;"));
			Assert.That(writer, Does.Contain("public readonly int ContactRowsPerPair = 64;"));
			Assert.That(writer, Does.Contain("AiMatchLogWriter.AppendNumber(b, \"truncated\""), "a cut list says so");
			Assert.That(writer, Does.Contain("seat.Regions.Clear()").Or.Contain("s.Regions.Clear()"), "the per-sample table is cleared, not grown");
		}

		[Test]
		public void TheRowKindsTheScorerReads()
		{
			var writer = Writer();
			foreach (var kind in new[] { "\"region_truth\"", "\"region_memory\"", "\"army_centre\"", "\"garrison\"", "\"enemy_contact\"", "\"truth_cost\"" })
				Assert.That(writer, Does.Contain("Start(" + kind), kind);

			Assert.That(writer, Does.Contain("internal const string Schema = \"cameo-truth\";"));
			Assert.That(writer, Does.Contain("AiMatchLogWriter.AppendString(b, \"game_uid\", uid);"), "the join key of the match, situation and player logs");
			Assert.That(writer, Does.Contain("AiMatchLogWriter.SeatKey(world, p)"), "the match-log seat key (seat_<index+1>), one mapping for the scorer");
		}

		[Test]
		public void TheFiveMillisecondClaimIsMeasuredAndWrittenOnce()
		{
			var writer = Writer();
			Assert.That(writer, Does.Contain("Note(started, ref sampleMaxUs, ref sampleCalls, ref sampleOver);"), "the sample pass is timed");
			Assert.That(writer, Does.Contain("Note(started, ref contactMaxUs, ref contactCalls, ref contactOver);"), "the contact pass is timed");
			Assert.That(writer, Does.Contain("const long OverMicros = 5000;"));
			Assert.That(writer, Does.Contain("WriteCost(world.WorldTick);"), "one truth_cost row at game over");
			Assert.That(writer, Does.Contain("\"sample_over_5ms\"").And.Contain("\"contact_over_5ms\""));
		}

		[Test]
		public void TheSampleIsOutsideTheFirstTicksAndAtTheDeclaredPeriods()
		{
			var writer = Writer();
			Assert.That(writer, Does.Contain("if (tick <= 0)"), "no sample at tick 0");
			Assert.That(writer, Does.Contain("tick % info.ContactIntervalTicks == 0"));
			Assert.That(writer, Does.Contain("tick % info.SampleIntervalTicks == 0"));
			Assert.That(writer, Does.Contain("public readonly int SampleIntervalTicks = 750;"), "the player sample period, so the truth lines up with the 750-tick samples");
		}

		static int Count(string text, string needle) => text.Split(needle).Length - 1;
	}
}
