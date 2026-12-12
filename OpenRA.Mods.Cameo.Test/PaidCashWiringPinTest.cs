// M8-0b G2 / N2 wiring pins: the paid-cash and pay-stall samplers are DEV-only, share one queue walk per tick, and run before the body.
using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class PaidCashWiringPinTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string BaseBuilder() => Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");

		[Test]
		public void PaidCashMeterIsOwnedByTheBaseBuilder()
		{
			Assert.That(BaseBuilder(), Does.Contain("readonly PaidCashPerQueue paidCash = new(SpendIncomeWindowTicks);"));
		}

		[Test]
		public void PaidCashReadsCumulativePaidFromTotalMinusRemainingAndTheDoneFlag()
		{
			Assert.That(BaseBuilder(), Does.Contain("paidCash.Observe(item, queueId, item.TotalCost - item.RemainingCost, item.Done);"));
		}

		[Test]
		public void PaidCashSamplingIsDevOnlyAndRunsBeforeTheBody()
		{
			var text = BaseBuilder();
			var sample = text.IndexOf("SamplePaidCash();\n", StringComparison.Ordinal);
			var body = text.IndexOf("BotTickBody(bot);", StringComparison.Ordinal);
			Assert.That(sample, Is.GreaterThanOrEqualTo(0), "the call exists");
			Assert.That(body, Is.GreaterThan(sample), "the sample runs before the body");
			Assert.That(text.LastIndexOf("#if CAMEO_DEV_LOGGING", sample, StringComparison.Ordinal), Is.GreaterThanOrEqualTo(0), "the call is inside a DEV guard");
		}

		[Test]
		public void PaidCashRowCarriesPaidLeftUnfinishedAndIncomplete()
		{
			Assert.That(BaseBuilder(), Does.Contain("eco_income window_end={world.WorldTick} queue={kv.Key} paid={kv.Value.Paid} left_unfinished={kv.Value.LeftUnfinished} incomplete={(kv.Value.Incomplete ? 1 : 0)}"));
		}

		[Test]
		public void OneQueueWalkIsSharedByBothSamplersAndRunsFirstOnce()
		{
			Assert.That(BaseBuilder(), Does.Contain("CollectTrackedQueues();\n\t\t\tSamplePayStall();\n\t\t\tSamplePaidCash();"));
		}

		[Test]
		public void NoPerTickDistinctOrPowerLookupRemains()
		{
			var text = BaseBuilder();
			Assert.That(text, Does.Not.Contain("FindQueues(player, category).Distinct()"));
			Assert.That(text, Does.Contain("payStallPowerResolved"), "the PowerManager is resolved once");
		}

		[Test]
		public void ProducerPausedIsLookedUpOncePerQueue()
		{
			Assert.That(BaseBuilder(), Does.Contain("payStallProducerTraits.TryGetValue(queue, out var traits)"));
		}
	}
}
