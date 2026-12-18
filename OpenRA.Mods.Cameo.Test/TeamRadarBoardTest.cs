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
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>BWM step 5 slice 4: one radar frame and one track table per team (row bwm_team_radar_tracks). The board is world-free, so its rules run for real; the module's routing is pinned on source.</summary>
	[TestFixture]
	public class TeamRadarBoardTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");
		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		const string ModulePath = "mods/Cameo/Traits/BotModules/RadarContactsBotModule.cs";

		[Test]
		public void FrameIsCurrentForOneIntervalOnly()
		{
			Assert.That(TeamRadarBoard.FrameCurrent(-1, 0, 25), Is.False, "no frame yet");
			Assert.That(TeamRadarBoard.FrameCurrent(100, 100, 25), Is.True);
			Assert.That(TeamRadarBoard.FrameCurrent(100, 124, 25), Is.True);
			Assert.That(TeamRadarBoard.FrameCurrent(100, 125, 25), Is.False, "a full interval old is rebuilt");
			Assert.That(TeamRadarBoard.FrameCurrent(100, 99, 25), Is.False, "a frame from the future is never current");
		}

		[Test]
		public void OnlyTheFirstMemberOfAnIntervalOpensTheFrame()
		{
			var board = new TeamRadarBoard();
			Assert.That(board.TryBeginFrame(10, 25), Is.True);
			Assert.That(board.TryBeginFrame(10, 25), Is.False, "second member, same tick");
			Assert.That(board.TryBeginFrame(34, 25), Is.False, "third member, inside the interval");
			Assert.That(board.TryBeginFrame(35, 25), Is.True, "the next interval opens a new frame");
			Assert.That(board.FrameTick, Is.EqualTo(35));
		}

		[Test]
		public void NewFrameResetsTheProviderCount()
		{
			var board = new TeamRadarBoard();
			board.TryBeginFrame(0, 25);
			board.FrameProviders = 7;
			board.TryBeginFrame(25, 25);
			Assert.That(board.FrameProviders, Is.EqualTo(0));
		}

		[Test]
		public void FirstSightingAnchorsWithZeroDrift()
		{
			var board = new TeamRadarBoard();
			var track = board.Sample(5, new CPos(10, 20), 100, 25);
			Assert.That(track.VXPerKilotick, Is.EqualTo(0));
			Assert.That(track.Cell, Is.EqualTo(new CPos(10, 20)));
			Assert.That(track.Tick, Is.EqualTo(100));
		}

		[Test]
		public void AllySightingInsideTheIntervalDoesNotShortenTheBaseline()
		{
			var board = new TeamRadarBoard();
			board.Sample(5, new CPos(10, 20), 100, 25);

			// A second ally sights it 3 ticks later: no fold, the anchor and the zero drift stay.
			var track = board.Sample(5, new CPos(10, 21), 103, 25);
			Assert.That(track.Tick, Is.EqualTo(100));
			Assert.That(track.VYPerKilotick, Is.EqualTo(0));

			// A full interval after the anchor the drift is the delta over that interval.
			track = board.Sample(5, new CPos(15, 20), 125, 25);
			Assert.That(track.VXPerKilotick, Is.EqualTo(200));
			Assert.That(track.Tick, Is.EqualTo(125));
		}

		[Test]
		public void TwoMembersShareOneTrackPerActor()
		{
			var board = new TeamRadarBoard();
			var a = board.Sample(9, new CPos(1, 1), 0, 25);
			var b = board.Sample(9, new CPos(1, 1), 0, 25);
			Assert.That(b, Is.SameAs(a));
			Assert.That(board.Tracks.Count, Is.EqualTo(1));
		}

		[Test]
		public void AgedTracksAreDroppedAndOthersKept()
		{
			var board = new TeamRadarBoard();
			board.Sample(1, new CPos(0, 0), 0, 25);
			board.Sample(2, new CPos(0, 0), 200, 25);
			board.AgeTracks(300, 250);
			Assert.That(board.Tracks.ContainsKey(1), Is.False, "dark for 300 > 250 ticks");
			Assert.That(board.Tracks.ContainsKey(2), Is.True);
		}

		[Test]
		public void TrackTableIsCappedAndAFullTableGivesZeroDrift()
		{
			var board = new TeamRadarBoard();
			for (uint i = 0; i < TeamRadarBoard.MaxTracks; i++)
				Assert.That(board.Sample(i, new CPos(0, 0), 0, 25), Is.Not.Null);

			Assert.That(board.FullRefusals, Is.EqualTo(0));
			Assert.That(board.Sample(TeamRadarBoard.MaxTracks + 1, new CPos(0, 0), 0, 25), Is.Null);
			Assert.That(board.FullRefusals, Is.EqualTo(1), "a refusal is counted so a full table is visible in DEV");
			Assert.That(board.Tracks.Count, Is.EqualTo(TeamRadarBoard.MaxTracks));
			Assert.That(board.Sample(3, new CPos(0, 0), 0, 25), Is.Not.Null, "an existing track still answers");
		}

		[Test]
		public void ModuleRoutesThroughTheBoardOnlyWhenTheRowIsOn()
		{
			var src = Source(ModulePath);
			Assert.That(src, Does.Contain("public readonly bool TeamTracks01 = false;"), "off in code, armed in ai.yaml");
			Assert.That(src, Does.Contain("bool TeamTracksOn => Info.TeamTracks01 && !ablateTeamTracks.Off(player, AblationIds.TeamRadarTracks);"));
			Assert.That(src, Does.Contain("_ = ablateTeamTracks.Off(player, AblationIds.TeamRadarTracks); // LATCH-LOAD-01"));
			Assert.That(src, Does.Contain("teamBoard ??= TeamBrain.For(world, player).Board<TeamRadarBoard>()"));
			Assert.That(src, Does.Contain("if (board == null)\n\t\t\t\tAgeTracks(tracks, tick, Info.TrackGraceTicks);"), "the old path still ages its own table");
		}

		[Test]
		public void TheFullTableLineIsDevOnly()
		{
			var board = Source("mods/Cameo/Traits/BotModules/TeamRadarBoard.cs");
			Assert.That(board, Does.Contain("[Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tinternal void ReportFullDev(int tick)"));
			Assert.That(Source(ModulePath), Does.Contain("activeBoard?.ReportFullDev(tick);"));
		}

		[Test]
		public void FrameWalkDoesNotDependOnTheOpeningMembersWatcherGate()
		{
			// A member without a granted watcher may open the frame; the walk must still run for the others.
			var src = Source(ModulePath);
			var open = src.IndexOf("board.TryBeginFrame(", StringComparison.Ordinal);
			var walk = src.IndexOf("board.FrameProviders = WalkProviders(board.Candidates);", StringComparison.Ordinal);
			var gate = src.IndexOf("if (anyWatcherGranted)\n\t\t\t\t{\n\t\t\t\t\tproviderCount = board.FrameProviders;\n\t\t\t\t\tforeach (var a in board.Candidates)", StringComparison.Ordinal);
			Assert.That(open, Is.GreaterThan(0));
			Assert.That(walk, Is.GreaterThan(open));
			Assert.That(gate, Is.GreaterThan(walk), "the member's own gate applies only to its admission loop");
		}

		[Test]
		public void EveryMemberStillAppliesItsOwnDotTest()
		{
			var src = Source(ModulePath);
			Assert.That(src, Does.Contain("AddContact(a, tick);"));
			Assert.That(src, Does.Contain("CameoRangedGpsDotEffect.ShouldRenderDot("), "the renderer's own predicate stays per member");
			Assert.That(src, Does.Contain("activeBoard.Sample(id, cell, tick, Info.ContactsIntervalTicks)"));
		}

		[Test]
		public void BoardIsRegisteredAsANeutralRowWithItsAblationId()
		{
			Assert.That(Source("mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.TeamMemory.cs"), Does.Contain("TeamRadarTracks = \"bwm_team_radar_tracks\""));
			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  bwm_team_radar_tracks: neutral"));
			Assert.That(switches, Does.Contain("\n  bwm_team_radar_tracks:             #"));
		}
	}
}
