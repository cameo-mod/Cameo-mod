#region Copyright & License Information
/* Copyright (c) The OpenRA Combined Arms Developers and Contributors. GPLv3 or later. */
#endregion
#if CAMEO_DEV_LOGGING
using System.Text.Json;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class McvDelayGateLogTest
	{
		[Test]
		public void EmissionSnapshotKeepsIdentityAndExactRemainingValues()
		{
			var line = UnitBuilderBotModuleCA.McvDelayGateLine(100, 2, "mcv", "Vehicle", 42, true, 120, 150);
			using var json = JsonDocument.Parse(line.Build());
			var row = json.RootElement;
			Assert.That(row.GetProperty("stage").GetString(), Is.EqualTo("order_emitted"));
			Assert.That(row.GetProperty("topic").GetString(), Is.EqualTo("mcv_delay_gate_pass"));
			Assert.That(row.GetProperty("item").GetString(), Is.EqualTo("mcv"));
			Assert.That(row.GetProperty("queue").GetString(), Is.EqualTo("Vehicle"));
			Assert.That(row.GetProperty("producer_actor_id").GetInt64(), Is.EqualTo(42));
			Assert.That(row.GetProperty("unit_deadline").GetInt32(), Is.EqualTo(120));
			Assert.That(row.GetProperty("unit_remaining").GetInt32(), Is.EqualTo(20));
			Assert.That(row.GetProperty("building_deadline").GetInt32(), Is.EqualTo(150));
			Assert.That(row.GetProperty("building_remaining").GetInt32(), Is.EqualTo(50));
		}

		[Test]
		public void MissingAndExpiredDeadlinesRemainDistinct()
		{
			Assert.That(UnitBuilderBotModuleCA.McvDelayRemainingForLog(-1, 100), Is.EqualTo(-1));
			Assert.That(UnitBuilderBotModuleCA.McvDelayRemainingForLog(90, 100), Is.Zero);
			Assert.That(UnitBuilderBotModuleCA.McvDelayRemainingForLog(100, 100), Is.Zero);
		}
	}
}
#endif
