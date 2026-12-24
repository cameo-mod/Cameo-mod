#if CAMEO_DEV_LOGGING
using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class IssuerJoinTest
	{
		[Test]
		public void DeferredRequeueKeepsIdentityAndFilteredMembers()
		{
			var index = new IssuerJoinIndex(2);
			var fifo = new LinkedList<int[]>();
			var original = new[] { 11, 12, 13 };
			var first = fifo.AddLast(original);
			var second = fifo.AddLast(original);
			var serial = index.Add(first);
			var other = index.Add(second);
			Assert.That(serial, Is.Positive);
			Assert.That(other, Is.Not.EqualTo(serial));
			Assert.That(index.Add(new object()), Is.Zero);
			var waiting = index.Take(first);
			fifo.RemoveFirst();
			Assert.That(index.Restore(fifo.AddFirst(original), waiting), Is.True);
			Assert.That(index.Take(fifo.First), Is.EqualTo(serial));
			Assert.That(index.Take(first), Is.Zero);
			Assert.That(index.Take(second), Is.EqualTo(other));
			Assert.That(index.Count, Is.Zero);

			var issued = new List<int>();
			var calls = 0;
			var result = BotOrderDispatch.Run(
				() => ++calls == 1 ? original : BotOrderGroup.Filter(original, id => id != 12).Members,
				members => members.Length == 0, _ => false, () => true, _ => true,
				members => issued.AddRange(members), _ => { }, _ => { });
			Assert.That(result, Is.EqualTo(BotDispatchResult.Issued));
			Assert.That(issued, Is.EqualTo(new[] { 11, 13 }));
		}

		[Test]
		public void EvictionAndCloseForgetOldNodes()
		{
			var index = new IssuerJoinIndex(1);
			var node = new object();
			var id = index.Add(node);
			Assert.That(index.Take(node), Is.EqualTo(id));
			Assert.That(index.Add(node), Is.GreaterThan(id));
			index.Clear();
			Assert.That(index.Take(node), Is.Zero);
			Assert.That(index.Restore(node, 0), Is.False);
			Assert.That(new CameoLogHub().Join, Is.Null);
		}

		[TestCase(1, 0, 10, 10, 8, false)]
		[TestCase(1, 1, -1, 10, 8, false)]
		[TestCase(1, 1, 9, 10, 8, false)]
		[TestCase(0, 1, 10, 10, 8, false)]
		[TestCase(2, 1, 10, 10, 8, false)]
		[TestCase(1, 9, 10, 10, 8, false)]
		[TestCase(1, 8, 10, 10, 8, true)]
		public void EmptyColdStaleAmbiguousOrUnpaidMemoryIsUnknown(int providers, int count, int seen, int now, int left, bool usable) =>
			Assert.That(IssuerJoinRecorder.UsableMemory(providers, count, seen, now, left), Is.EqualTo(usable));

		[TestCase(0, 128, false)]
		[TestCase(1, 0, false)]
		[TestCase(64, 64, true)]
		[TestCase(64, 63, false)]
		[TestCase(65, 128, false)]
		public void BudgetAcceptsWholeGroupsOnly(int size, int left, bool expected) =>
			Assert.That(IssuerJoinRecorder.Fits(size, left), Is.EqualTo(expected));
	}
}
#endif
