#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Effects;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class TeamObserverBudgetM3A34Test
	{
		static string Source(string file) =>
			File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods", "Cameo", "Traits", file)).Replace("\r\n", "\n");

		[Test]
		public void ObserverMemoryWinsBeforeFallbackAndNeverReadsLiveActorsAtLookup()
		{
			var src = Source("AiMatchLogWriter.cs");
			var lookup = src.Split("BotMemoryOf(observer) is { } botMemory ?")[1].Split(';')[0];
			Assert.That(lookup.Trim(), Does.StartWith("botMemory.Remembered(enemy)"));
			Assert.That(lookup, Does.Contain("signatureMemory.TryGetValue(observer, out var memory) ? memory.Remembered(enemy) : null"));
			Assert.That(lookup, Does.Not.Contain("world.Actors"));
			var pass = src.Split("void UpdateSeenMemory(World world)")[1].Split("void PopulateSeenActorBuckets")[0];
			Assert.That(pass, Does.Not.Contain("world.Actors"));
			Assert.That(pass.Split("PopulateSeenActorBuckets(world)").Length, Is.EqualTo(2));
			Assert.That(pass, Does.Match(@"(?s)if \(BotMemoryOf\(observer\) != null\).*?continue;.*?if \(!populatedBuckets\).*?populatedBuckets = true;.*?PopulateSeenActorBuckets\(world\)"));
		}

		[Test]
		public void SharedFrameNeverSubstitutesForViewerPermission()
		{
			var src = Source("BotModules/RadarContactsBotModule.cs");
			var admission = src.Split("void AddContact(Actor a, int tick)")[1].Split("Emit(a.ActorID")[0];
			Assert.That(admission, Does.Match(@"(?s)ShouldRenderDot\(.*?providerInRange:.*?ProviderCountsForViewer\(.*?if \(!visible\)\s*return;"));
			Assert.That(admission, Does.Not.Contain(".Sample("));
			Assert.That(src, Does.Match(@"(?s)if \(anyWatcherGranted\)\s*\{\s*providerCount = board.FrameProviders;.*?foreach \(var a in board.Candidates\).*?if \(a.IsInWorld && !a.IsDead\)\s*AddContact\(a, tick\);"));

			var board = new TeamRadarBoard();
			var openings = 0;
			var admitted = 0;
			for (var tick = 100; tick < 150; tick++)
				for (var member = 0; member < 6; member++)
				{
					if (board.TryBeginFrame(tick, 25))
						openings++;

					if (!CameoRangedGpsDotEffect.ShouldRenderDot(false, member != 0, member == 1, false,
						member == 2, member == 3, member != 4, false))
						continue;

					admitted++;
					board.Sample(1, new CPos(tick, member), tick, 25);
				}

			Assert.That(openings, Is.EqualTo(2));
			Assert.That(admitted, Is.EqualTo(50));
			Assert.That(board.Tracks.Count, Is.EqualTo(1));
			Assert.That(board.Tracks[1].Tick, Is.EqualTo(125));
			Assert.That(board.Tracks[1].Cell, Is.EqualTo(new CPos(125, 5)));
		}

		[Test]
		public void TeamOreUnderDirtyPressureNeverReadsAnUnseenCellOrMultipliesBySeat()
		{
			var board = new TeamResourceBoard();
			const int Budget = TeamResourceView.SweepBudget;
			Assert.That(Budget, Is.EqualTo(512));
			var seed = new (CPos, string, int)[Budget];
			for (var x = 0; x < Budget; x++)
			{
				seed[x] = (new CPos(x, 0), "ore", 10);
				board.MarkDirty(new CPos(x, 1));
			}

			board.Seed(seed);
			var checks = 0;
			var reads = 0;
			var visits = 0;
			for (var member = 0; member < 6; member++)
				visits += board.Sweep(50, Budget, c =>
				{
					checks++;
					return c.Y == 0;
				}, c =>
				{
					Assert.That(c.Y, Is.Zero);
					reads++;
					return ("ore", 5);
				});

			Assert.That(visits, Is.EqualTo(Budget));
			Assert.That(checks, Is.EqualTo(Budget));
			Assert.That(reads, Is.EqualTo(Budget / 4));
			Assert.That(board.DirtyQueued, Is.EqualTo(Budget));
		}
	}
}
