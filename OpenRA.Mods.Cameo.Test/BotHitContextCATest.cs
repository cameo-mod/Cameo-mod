using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class BotHitContextCATest
	{
		[Test]
		public void QueuedEventSaveKeepsArrivalTickAsTheOriginalHitTick()
		{
			var queued = new AttackEvent { Seq = 5, ArrivalTick = 42, Recipient = new ModuleKey("", "") };
			var copy = (AttackEvent)BotEvent.Load(queued.Save().Value);
			Assert.That(copy.ArrivalTick, Is.EqualTo(42));
		}

		[Test]
		public void SnapshotKeepsTheOriginalTickAndVictim()
		{
			var value = new BotHitContextCA.Snapshot(42, 17);
			Assert.That(value.HitTick, Is.EqualTo(42));
			Assert.That(value.VictimId, Is.EqualTo(17u));
		}
	}
}
