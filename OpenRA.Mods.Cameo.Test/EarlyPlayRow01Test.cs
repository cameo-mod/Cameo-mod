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

using System.Text.Json;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// EARLY_PLAY_ROW_01 (DEV log only): the row early_play, read by R116, R117 and learned row 1.
	[TestFixture]
	public sealed class EarlyPlayRow01Test
	{
		static JsonElement Row(in EarlyPlayFacts facts) => JsonDocument.Parse(EarlyPlayRowCA.Line(1200, "squad_manager", 3, facts).Build()).RootElement;

		[Test]
		public void ALaunchRowCarriesThePlayAndNoResult()
		{
			var row = Row(new EarlyPlayFacts(EarlyPlayRowCA.Launch, EarlyPlayRowCA.Sneak, 1200, 4, 2400, "ltnk", "harvester",
				new CPos(10, 12), new CPos(70, 44), 2, -1, -1, -1, null));

			Assert.That(row.GetProperty("topic").GetString(), Is.EqualTo("early_play"));
			Assert.That(row.GetProperty("reason").GetString(), Is.EqualTo("launch"));
			Assert.That(row.GetProperty("seat").GetInt32(), Is.EqualTo(3));
			Assert.That(row.GetProperty("play").GetString(), Is.EqualTo("sneak_raid"));
			Assert.That(row.GetProperty("play_tick").GetInt32(), Is.EqualTo(1200));
			Assert.That(row.GetProperty("units").GetInt32(), Is.EqualTo(4));
			Assert.That(row.GetProperty("value").GetInt64(), Is.EqualTo(2400));
			Assert.That(row.GetProperty("lead_type").GetString(), Is.EqualTo("ltnk"));
			Assert.That(row.GetProperty("target_kind").GetString(), Is.EqualTo("harvester"));
			Assert.That(row.GetProperty("from_x").GetInt32(), Is.EqualTo(10));
			Assert.That(row.GetProperty("target_y").GetInt32(), Is.EqualTo(44));
			Assert.That(row.GetProperty("target_seat").GetInt32(), Is.EqualTo(2));
			Assert.That(row.TryGetProperty("own_lost", out _), Is.False, "a launch has no result");
			Assert.That(row.TryGetProperty("left_in_time", out _), Is.False);
		}

		[Test]
		public void AnEndRowCarriesTheResultAndJoinsByThePlayTick()
		{
			var row = Row(new EarlyPlayFacts(EarlyPlayRowCA.End, EarlyPlayRowCA.Harvester, 1200, 2, 2400, "ltnk", "harvester",
				null, new CPos(70, 44), -1, 1400, 900, 1, "hunt_over"));

			Assert.That(row.GetProperty("reason").GetString(), Is.EqualTo("end"));
			Assert.That(row.GetProperty("play_tick").GetInt32(), Is.EqualTo(1200));
			Assert.That(row.GetProperty("econ_killed").GetInt64(), Is.EqualTo(1400));
			Assert.That(row.GetProperty("own_lost").GetInt64(), Is.EqualTo(900));
			Assert.That(row.GetProperty("target_killed").GetInt32(), Is.EqualTo(1));
			Assert.That(row.GetProperty("left_in_time").GetBoolean(), Is.True);
			Assert.That(row.GetProperty("detail").GetString(), Is.EqualTo("hunt_over"));
			Assert.That(row.TryGetProperty("from_x", out _), Is.False, "no unit left: no cell, never 0,0");
			Assert.That(row.GetProperty("target_x").GetInt32(), Is.EqualTo(70));
		}

		[Test]
		public void APlayWithoutATargetWritesNoTargetCellAndUnknownStaysMinusOne()
		{
			var row = Row(new EarlyPlayFacts(EarlyPlayRowCA.End, EarlyPlayRowCA.Rush, 1500, 0, 1000, null, null,
				null, null, -1, -1, -1, -1, "squad_gone"));

			Assert.That(row.TryGetProperty("target_x", out _), Is.False);
			Assert.That(row.GetProperty("target_kind").GetString(), Is.EqualTo("unknown"));
			Assert.That(row.GetProperty("lead_type").GetString(), Is.EqualTo(string.Empty));
			Assert.That(row.GetProperty("econ_killed").GetInt64(), Is.EqualTo(-1));
			Assert.That(row.GetProperty("own_lost").GetInt64(), Is.EqualTo(-1));
			Assert.That(row.GetProperty("left_in_time").GetBoolean(), Is.False, "an unknown loss is never counted as left in time");
		}

		[TestCase(2400, 900, true)]
		[TestCase(2400, 0, true)]
		[TestCase(2400, 2400, false)]
		[TestCase(2400, 3000, false)]
		[TestCase(2400, -1, false)]
		[TestCase(0, 0, false)]
		public void LeftInTimeNeedsAKnownLossBelowTheLaunchedValue(long value, long lost, bool expected)
		{
			Assert.That(EarlyPlayRowCA.LeftInTime(value, lost), Is.EqualTo(expected));
		}
	}
}
