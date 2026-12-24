// SPDX-License-Identifier: GPL-3.0-or-later
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class LearnLoadRecordTest01
	{
		static JsonElement Written(object record) => JsonDocument.Parse(JsonSerializer.Serialize(record)).RootElement;

		[Test]
		public void NamesAreTheCheckerContractAndMissingValuesAreExplicitNulls()
		{
			var json = Written(LearnProcessDev.LoadRecord(default, null, "uid", "session", null, null, "NOT-A-DIGEST"));
			Assert.That(json.EnumerateObject().Select(p => p.Name), Is.EqualTo(new[]
			{
				"version", "launch_id", "game_uid", "session_id", "load_seq", "naval_basis",
				"process_id", "process_start_utc_ticks", "build_sha256", "feature_version", "feature_sha256"
			}));
			foreach (var name in new[] { "launch_id", "load_seq", "naval_basis", "process_id", "process_start_utc_ticks", "build_sha256" })
				Assert.That(json.GetProperty(name).ValueKind, Is.EqualTo(JsonValueKind.Null), name);
		}

		[Test]
		public void PresentValuesPassThrough()
		{
			var build = new string('a', 64);
			var launch = "0123456789abcdef0123456789abcdef";
			var json = Written(LearnProcessDev.LoadRecord(new LearnProcessDev(7, 9L), launch, "uid", "session", 1700000000L, false, build));
			Assert.That(json.GetProperty("version").GetInt32(), Is.EqualTo(1));
			Assert.That(json.GetProperty("launch_id").GetString(), Is.EqualTo(launch));
			Assert.That(json.GetProperty("game_uid").GetString(), Is.EqualTo("uid"));
			Assert.That(json.GetProperty("session_id").GetString(), Is.EqualTo("session"));
			Assert.That(json.GetProperty("load_seq").GetInt64(), Is.EqualTo(1700000000L));
			Assert.That(json.GetProperty("naval_basis").ValueKind, Is.EqualTo(JsonValueKind.False));
			Assert.That(json.GetProperty("process_id").GetInt32(), Is.EqualTo(7));
			Assert.That(json.GetProperty("process_start_utc_ticks").GetInt64(), Is.EqualTo(9L));
			Assert.That(json.GetProperty("build_sha256").GetString(), Is.EqualTo(build));
		}

		[Test]
		public void OnlyThirtyTwoLowerHexIsALaunchId()
		{
			foreach (var bad in new[] { "", new string('a', 31), new string('a', 33), new string('A', 32), new string('g', 32), new string('a', 31) + " " })
				Assert.That(Written(LearnProcessDev.LoadRecord(default, bad, "uid", "session", null, null, null)).GetProperty("launch_id").ValueKind,
					Is.EqualTo(JsonValueKind.Null), "'" + bad + "'");
		}
	}
}
