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
			// GATE3-RES-02: the one remaining queue Distinct is the save-time power clock snapshot (ReadyPowerQueueClocksForSave, already on master 26ceb62a7), not a per-tick sampler.
			Assert.That(text.Split("FindQueues(player, category).Distinct()").Length - 1, Is.EqualTo(1), "no per-tick Distinct: the samplers use CollectTrackedQueues");
			var save = text.IndexOf("Dictionary<PowerArbiter.ReadyQueueClockKey, int> ReadyPowerQueueClocksForSave()", StringComparison.Ordinal);
			var distinct = text.IndexOf("FindQueues(player, category).Distinct()", StringComparison.Ordinal);
			Assert.That(save, Is.GreaterThanOrEqualTo(0));
			Assert.That(distinct - save, Is.InRange(0, 600), "the remaining Distinct sits in the save-time snapshot");
			var samplers = text.Substring(text.IndexOf("void CollectTrackedQueues()", StringComparison.Ordinal));
			samplers = samplers.Substring(0, samplers.IndexOf("void SamplePaidCash()", StringComparison.Ordinal));
			Assert.That(samplers, Does.Not.Contain(".Distinct())"), "the shared queue walk de-duplicates without Distinct");
			Assert.That(text, Does.Contain("payStallPowerResolved"), "the PowerManager is resolved once");
		}

		[Test]
		public void ProducerPausedIsLookedUpOncePerQueue()
		{
			Assert.That(BaseBuilder(), Does.Contain("payStallProducerTraits.TryGetValue(queue, out var traits)"));
		}
	}
}
