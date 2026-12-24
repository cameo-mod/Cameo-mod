// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class SafeRouteCA01Test
	{
		static readonly CPos Source = new(7, 8);
		static readonly CPos Goal = new(12, 8);

		[Test]
		public void PlainSearchesAlwaysCountAndDoNotSpendTheCallerSubCap()
		{
			var service = new SafeRouteCA();
			service.CountPlain(10);
			service.CountPlain(10);

			var request = new SafeRouteCA.Request(10, "a", 0, 1, 0, null, _ => [Goal, Source]);
			Assert.That(service.Find(request).Status, Is.EqualTo(SafeRouteCA.Status.Found));
			Assert.That(service.Find(request).Status, Is.EqualTo(SafeRouteCA.Status.Deferred));
			service.CountPlain(10);
			Assert.That(service.Used(10), Is.EqualTo(4));
			Assert.That(service.Find(request with { Tick = 11, CallerCap = 0 }).Status, Is.EqualTo(SafeRouteCA.Status.Deferred));
			Assert.That(service.Used(11), Is.Zero);
			Assert.That(service.Find(request with { Tick = 11 }).Status, Is.EqualTo(SafeRouteCA.Status.Found));
			Assert.That(service.Used(11), Is.EqualTo(1));
		}

		[Test]
		public void SameTickMemoOwnsTheSourceFirstPathAndHasNoCharge()
		{
			var service = new SafeRouteCA();
			var original = new List<CPos> { Goal, Source };
			var request = new SafeRouteCA.Request(10, "a", 99, 1, 0, null, _ => original);
			Assert.That(service.Find(request).Path, Is.EqualTo(new[] { Source, Goal }));

			original.Clear();
			var hit = service.Find(request);
			Assert.That(hit.Status, Is.EqualTo(SafeRouteCA.Status.FromMemo));
			Assert.That(hit.Path, Is.EqualTo(new[] { Source, Goal }));
			Assert.That(service.Used(10), Is.EqualTo(1));
			Assert.That(service.Find(request with { CallerId = "b" }).Status, Is.EqualTo(SafeRouteCA.Status.NoPath));
			Assert.That(service.Find(request with { Tick = 11 }).Status, Is.EqualTo(SafeRouteCA.Status.NoPath));
		}

		[Test]
		public void DistinctCellLimitPreservesCallerCostAndRemembersOnlyTheOverrun()
		{
			var service = new SafeRouteCA();
			var request = new SafeRouteCA.Request(10, "a", 99, null, 1, _ => 17, cost =>
			{
				Assert.That(cost(Source), Is.EqualTo(17));
				Assert.That(cost(Source), Is.EqualTo(17), "a repeated cell costs no second slot");
				cost(Goal);
				return [Goal, Source];
			}, OverrunHoldTicks: 3);

			var first = service.Find(request);
			Assert.That(first.Status, Is.EqualTo(SafeRouteCA.Status.Overrun));
			Assert.That(first.Cells, Is.EqualTo(2));
			Assert.That(service.Find(request with { Tick = 12 }).Status, Is.EqualTo(SafeRouteCA.Status.Overrun));
			Assert.That(service.Used(12), Is.Zero);
			Assert.That(service.Find(request with { Tick = 13, CellLimit = 2 }).Status, Is.EqualTo(SafeRouteCA.Status.Found));
		}
	}
}
