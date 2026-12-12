// M8-0b G3 wiring pins: the payment-stall sampling is DEV-only and runs once per bot tick, before the body.
using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class PayStallWiringPinTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string BaseBuilder() => Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");

		[Test]
		public void PayStallTrackerIsOwnedByTheBaseBuilder()
		{
			Assert.That(BaseBuilder(), Does.Contain("readonly PayStallTracker payStall = new();"));
		}

		[Test]
		public void PayStallSamplingIsDevOnlyAndRunsBeforeTheBody()
		{
			var text = BaseBuilder();
			var sample = text.IndexOf("SamplePayStall();\n", StringComparison.Ordinal);
			var body = text.IndexOf("BotTickBody(bot);", StringComparison.Ordinal);
			Assert.That(sample, Is.GreaterThanOrEqualTo(0), "the call exists");
			Assert.That(body, Is.GreaterThan(sample), "the sample runs before the body");
			Assert.That(text.LastIndexOf("#if CAMEO_DEV_LOGGING", sample, StringComparison.Ordinal), Is.GreaterThanOrEqualTo(0), "the call is inside a DEV guard");
		}

		[Test]
		public void PayStallRowNameMatchesDesignAddendum04()
		{
			Assert.That(BaseBuilder(), Does.Contain("eco_pay_stall queue="));
		}
	}
}
