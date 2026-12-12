// M8-0b G1: the per-refinery income book (one delivery = one ledger entry) and wiring pins for the DEV trait.
using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class PerRefineryIncomeBookTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void OneDeliveryIsOneLedgerEntry()
		{
			var book = new PerRefineryIncomeBook<string>(250);
			var a = "refinery-a";
			Assert.That(book.AddDelivery(a, 10, 100, 5), Is.EqualTo(1));
			Assert.That(book.Count, Is.EqualTo(1));
			Assert.That(book.LedgerOf(a), Is.Not.Null);
			Assert.That(book.LedgerOf(a).Horizon(10).Delivered, Is.EqualTo(100));
		}

		[Test]
		public void TwoRefineriesKeepTheirOwnLedgers()
		{
			var book = new PerRefineryIncomeBook<string>(250);
			book.AddDelivery("a", 10, 100, 5);
			book.AddDelivery("b", 10, 50, 5);
			Assert.That(book.Count, Is.EqualTo(2));
			Assert.That(book.LedgerOf("a").Horizon(10).Delivered, Is.EqualTo(100));
			Assert.That(book.LedgerOf("b").Horizon(10).Delivered, Is.EqualTo(50));
		}

		[Test]
		public void DeliveriesToOneRefineryAccumulateInItsLedgerOnly()
		{
			var book = new PerRefineryIncomeBook<string>(250);
			book.AddDelivery("a", 10, 100, 5);
			book.AddDelivery("a", 20, 150, 5);
			Assert.That(book.Count, Is.EqualTo(1));
			Assert.That(book.LedgerOf("a").Horizon(20).Delivered, Is.EqualTo(250));
		}

		[Test]
		public void WeightIsZeroBecauseTheNotificationHasNoCapacity()
		{
			var book = new PerRefineryIncomeBook<string>(250);
			book.AddDelivery("a", 10, 100, 5);
			Assert.That(book.LedgerOf("a").Horizon(10).WeightedMilli, Is.EqualTo(0));
		}

		[Test]
		public void UnknownRefineryHasNoLedger()
		{
			var book = new PerRefineryIncomeBook<string>(250);
			Assert.That(book.LedgerOf("missing"), Is.Null);
		}

		[Test]
		public void NonPositiveWindowIsRefused()
		{
			Assert.Throws<ArgumentOutOfRangeException>(() => new PerRefineryIncomeBook<string>(0));
		}

		[Test]
		public void TheTraitIsDevOnlyAndDelegatesToTheBook()
		{
			var text = Source("mods/CA/Traits/PerRefineryIncomeDev.cs");
			Assert.That(text, Does.Contain("#if CAMEO_DEV_LOGGING"));
			Assert.That(text, Does.Contain("public class PerRefineryIncomeDevInfo : TraitInfo"));
			Assert.That(text, Does.Contain("book.AddDelivery(refinery, tick, value, count);"));
		}
	}
}
