// M8-0b G1: the per-refinery income roll-up (one delivery = one entry; zero callbacks counted apart; one row per refinery per closed window),
// and pins that the recorder is the one observer that feeds it. The second observer trait is gone (Orchestrator ruling on N1).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class PerRefineryIncomeBookTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void OneDeliveryIsOneEntryAndCountsInTheTotal()
		{
			var book = new PerRefineryIncomeBook<string>(250);
			Assert.That(book.AddDelivery("a", 10, 100, 5), Is.EqualTo(1));
			Assert.That(book.Count, Is.EqualTo(1));
			Assert.That(book.LedgerOf("a"), Is.Not.Null);
			Assert.That(book.DeliveredTotal("a", 10), Is.EqualTo(100));
		}

		[Test]
		public void TwoDeliveriesInOneTickAreTwoEntries()
		{
			var book = new PerRefineryIncomeBook<string>(250);
			Assert.That(book.AddDelivery("a", 10, 100, 5), Is.EqualTo(1));
			Assert.That(book.AddDelivery("a", 10, 50, 5), Is.EqualTo(1));
			Assert.That(book.DeliveredTotal("a", 10), Is.EqualTo(150));
			var rows = new List<PerRefineryWindow<string>>();
			book.CloseWindows(250, rows);
			Assert.That(rows.Count, Is.EqualTo(1));
			Assert.That(rows[0].Deliveries, Is.EqualTo(2));
			Assert.That(rows[0].Value, Is.EqualTo(150));
		}

		[Test]
		public void TwoRefineriesKeepTheirOwnTotals()
		{
			var book = new PerRefineryIncomeBook<string>(250);
			book.AddDelivery("a", 10, 100, 5);
			book.AddDelivery("b", 10, 50, 5);
			Assert.That(book.Count, Is.EqualTo(2));
			Assert.That(book.DeliveredTotal("a", 10), Is.EqualTo(100));
			Assert.That(book.DeliveredTotal("b", 10), Is.EqualTo(50));
		}

		[Test]
		public void DeliveriesToOneRefineryAccumulateInItsTotalOnly()
		{
			var book = new PerRefineryIncomeBook<string>(250);
			book.AddDelivery("a", 10, 100, 5);
			book.AddDelivery("a", 20, 150, 5);
			Assert.That(book.Count, Is.EqualTo(1));
			Assert.That(book.DeliveredTotal("a", 20), Is.EqualTo(250));
		}

		[Test]
		public void StorageFullZeroCallbackIsCountedAsZeroNotADelivery()
		{
			var book = new PerRefineryIncomeBook<string>(250);
			Assert.That(book.AddDelivery("a", 10, 0, 0), Is.EqualTo(0));
			Assert.That(book.Count, Is.EqualTo(0), "a zero callback makes no ledger");
			Assert.That(book.DeliveredTotal("a", 10), Is.EqualTo(0));
			var rows = new List<PerRefineryWindow<string>>();
			book.CloseWindows(250, rows);
			Assert.That(rows.Count, Is.EqualTo(1));
			Assert.That(rows[0].Deliveries, Is.EqualTo(0));
			Assert.That(rows[0].ZeroCallbacks, Is.EqualTo(1));
			Assert.That(rows[0].Value, Is.EqualTo(0));
		}

		[Test]
		public void AZeroWeightWindowStillCountsInTheTotal()
		{
			var book = new PerRefineryIncomeBook<string>(250);
			book.AddDelivery("a", 10, 100, 5);
			Assert.That(book.DeliveredTotal("a", 10), Is.EqualTo(100), "the notification has no capacity, so the weight is 0; the total does not skip it");
			Assert.That(book.DeliveredTotal("a", 300), Is.EqualTo(100), "the window stays in the retained ring");
		}

		[Test]
		public void ARefusedDeliveryChangesNothing()
		{
			var book = new PerRefineryIncomeBook<string>(250);
			Assert.That(book.AddDelivery("a", -1, 100, 5), Is.EqualTo(0));
			Assert.That(book.AddDelivery("a", 10, -100, 5), Is.EqualTo(0));
			Assert.That(book.Count, Is.EqualTo(0));
		}

		[Test]
		public void CloseWindowsGivesOneRowPerRefineryPerClosedWindowOnce()
		{
			var book = new PerRefineryIncomeBook<string>(250);
			book.AddDelivery("a", 10, 100, 5);
			book.AddDelivery("b", 20, 50, 5);
			var rows = new List<PerRefineryWindow<string>>();
			Assert.That(book.CloseWindows(10, rows), Is.EqualTo(0), "window 0 is still open");
			Assert.That(book.CloseWindows(250, rows), Is.EqualTo(2));
			Assert.That(rows.Select(r => r.Refinery).OrderBy(r => r), Is.EqualTo(new[] { "a", "b" }));
			Assert.That(rows.All(r => r.WindowIndex == 0), Is.True);
			rows.Clear();
			Assert.That(book.CloseWindows(260, rows), Is.EqualTo(0), "a closed window is not emitted twice");
		}

		[Test]
		public void AWindowThatClosedBeforeTheNextDeliveryIsNotLost()
		{
			var book = new PerRefineryIncomeBook<string>(250);
			book.AddDelivery("a", 10, 100, 5);
			book.AddDelivery("a", 300, 50, 5);
			var rows = new List<PerRefineryWindow<string>>();
			book.CloseWindows(300, rows);
			Assert.That(rows.Count, Is.EqualTo(1));
			Assert.That(rows[0].WindowIndex, Is.EqualTo(0));
			Assert.That(rows[0].Value, Is.EqualTo(100));
			rows.Clear();
			book.CloseWindows(550, rows);
			Assert.That(rows.Count, Is.EqualTo(1));
			Assert.That(rows[0].WindowIndex, Is.EqualTo(1));
			Assert.That(rows[0].Value, Is.EqualTo(50));
		}

		[Test]
		public void TheRowHasNoHarvesterCapacity()
		{
			var names = typeof(PerRefineryWindow<string>).GetProperties().Select(p => p.Name);
			Assert.That(names, Does.Not.Contain("Capacity"));
			var add = typeof(PerRefineryIncomeBook<string>).GetMethod("AddDelivery");
			Assert.That(add.GetParameters().Select(p => p.Name), Is.EquivalentTo(new[] { "refinery", "tick", "value", "count" }));
		}

		[Test]
		public void NonPositiveWindowIsRefused()
		{
			Assert.Throws<ArgumentOutOfRangeException>(() => new PerRefineryIncomeBook<string>(0));
		}

		[Test]
		public void TheRecorderIsTheOneObserverAndFeedsTheBookAfterTheOwnerCheck()
		{
			var text = Source("mods/Cameo.Dev/AiEconomyHealthRecorderDev.cs");
			var owner = text.IndexOf("if (state == null || finished || refinery.Owner != self.Owner)", StringComparison.Ordinal);
			var feed = text.IndexOf("incomeBook.AddDelivery(refinery.ActorID, tick, value, count);", StringComparison.Ordinal);
			Assert.That(owner, Is.GreaterThanOrEqualTo(0), "the owner filter is kept: a captured refinery credits its new owner");
			Assert.That(feed, Is.GreaterThan(owner), "the book is fed after the owner filter");
		}

		[Test]
		public void TheSecondObserverTraitIsGone()
		{
			Assert.That(File.Exists(Path.Combine(AppContext.BaseDirectory, "source", "mods/CA/Traits/PerRefineryIncomeDev.cs")), Is.False);
		}
	}
}
