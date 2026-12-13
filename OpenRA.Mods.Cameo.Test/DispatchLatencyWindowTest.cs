// M2-c step 2 (proof 04 R5): the DEV enqueue-to-dispatch counter, and its wiring in ModularBot. Pure arithmetic; no world.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class DispatchLatencyWindowTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void MaxAndNearestRankP95OfOneIssuer()
		{
			var w = new DispatchLatencyWindow();
			w.Observe("GarrisonDefenseBotModule", 5);
			w.Observe("GarrisonDefenseBotModule", 1);
			w.Observe("GarrisonDefenseBotModule", 3);
			var rows = new List<DispatchLatencyRow>();
			Assert.That(w.Close(rows), Is.EqualTo(1));
			Assert.That(rows[0].Count, Is.EqualTo(3));
			Assert.That(rows[0].Max, Is.EqualTo(5));
			Assert.That(rows[0].P95, Is.EqualTo(5), "nearest rank: ceil(0.95 * 3) = 3rd of [1,3,5]");
		}

		[Test]
		public void P95OfTwentyIsTheNineteenth()
		{
			var w = new DispatchLatencyWindow();
			for (var i = 1; i <= 20; i++)
				w.Observe("LoadCargoBotModuleAS", i);
			var rows = new List<DispatchLatencyRow>();
			w.Close(rows);
			Assert.That(rows[0].P95, Is.EqualTo(19));
			Assert.That(rows[0].Max, Is.EqualTo(20));
		}

		[Test]
		public void IssuersAreRowsOfTheirOwn()
		{
			var w = new DispatchLatencyWindow();
			w.Observe("A", 2);
			w.Observe("B", 7);
			var rows = new List<DispatchLatencyRow>();
			w.Close(rows);
			Assert.That(rows.Count, Is.EqualTo(2));
			Assert.That(rows.Single(r => r.Issuer == "A").Max, Is.EqualTo(2));
			Assert.That(rows.Single(r => r.Issuer == "B").Max, Is.EqualTo(7));
		}

		[Test]
		public void CloseClearsTheWindow()
		{
			var w = new DispatchLatencyWindow();
			w.Observe("A", 2);
			var rows = new List<DispatchLatencyRow>();
			w.Close(rows);
			rows.Clear();
			Assert.That(w.Close(rows), Is.EqualTo(0));
			Assert.That(rows, Is.Empty);
		}

		[Test]
		public void ACloseWithoutNewSamplesIsEmptyAndDoesNotThrow()
		{
			var w = new DispatchLatencyWindow();
			w.Observe("A", 3);
			var rows = new List<DispatchLatencyRow>();
			Assert.That(w.Close(rows), Is.EqualTo(1));
			Assert.That(w.Close(rows), Is.EqualTo(0), "a second close with no samples appends nothing and does not throw");
			Assert.That(rows.Count, Is.EqualTo(1));
		}

		[Test]
		public void AThenBInSuccessiveWindowsGivesEachItsOwnRow()
		{
			var w = new DispatchLatencyWindow();
			var rows = new List<DispatchLatencyRow>();
			w.Observe("A", 2);
			w.Close(rows);
			w.Observe("B", 9);
			w.Close(rows);
			Assert.That(rows.Count, Is.EqualTo(2));
			Assert.That(rows[0].Issuer, Is.EqualTo("A"));
			Assert.That(rows[1].Issuer, Is.EqualTo("B"));
			Assert.That(rows[1].Max, Is.EqualTo(9), "B's window holds only B's sample; A does not reappear");
		}

		[Test]
		public void ANegativeLatencyAndANullIssuerAreHandled()
		{
			var w = new DispatchLatencyWindow();
			w.Observe("A", -1);
			w.Observe(null, 4);
			var rows = new List<DispatchLatencyRow>();
			w.Close(rows);
			Assert.That(rows.Count, Is.EqualTo(1), "a negative latency is not a sample");
			Assert.That(rows[0].Issuer, Is.EqualTo("?"));
		}

		[Test]
		public void ModularBotCountsOnlyAtDispatchInTheDevBuildAndCarriesTheEnqueueTick()
		{
			var text = Source("mods/Cameo/Traits/ModularBot.cs");
			Assert.That(text, Does.Contain("int EnqueuedTick)> orders"), "every order carries its enqueue tick");
			var dispatch = text.IndexOf("NotifyDisposition(true, item.Order, BotOrderOutcome.IssuedToWorld);", StringComparison.Ordinal);
			var observe = text.IndexOf("dispatchLatency.Observe(item.Issuer, world.WorldTick - item.EnqueuedTick);", StringComparison.Ordinal);
			Assert.That(observe, Is.GreaterThan(dispatch), "the sample is taken at the dispatch");
			Assert.That(text.LastIndexOf("#if CAMEO_DEV_LOGGING", observe, StringComparison.Ordinal), Is.GreaterThanOrEqualTo(0), "DEV only");
		}
	}
}
