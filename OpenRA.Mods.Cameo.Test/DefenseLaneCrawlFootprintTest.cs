using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class DefenseLaneCrawlFootprintTest
	{
		// Contract fixture for a supplied placement mask. The held base only populates
		// this mask from refinery episodes. Prove live crawl publication separately
		// before activation, including the released advisor and deferred queue path.
		static CPos[] Tiles(CPos origin) => new[] { origin, new CPos(origin.X + 1, origin.Y) };

		[TestCase(6, 12)]
		[TestCase(14, 20)]
		public void SuppliedCrawlMaskExcludesOverlappingTailUntilRelease(int offset, int radius)
		{
			var anchor = new CPos(20, 20);
			var yards = new[] { anchor };
			var x = anchor.X + offset;
			var preferred = new CPos(x, 21);
			var beside = new CPos(x, 19);
			var mask = new RefineryReservationMask();
			var cells = new List<CPos>();
			for (var i = 0; i < 5; i++)
			{
				var link = new CPos(x + 1 + 2 * i, 21);
				cells.AddRange(Tiles(link));
			}

			mask.Set(1, cells);
			bool Blocked(CPos origin) => mask.Blocks(Tiles(origin), RefineryReservationMask.None);
			Assert.That(mask.TryOwner(preferred, out _), Is.False);
			Assert.That(Blocked(preferred), Is.True, "only the second defence tile overlaps");
			foreach (var cell in cells)
				Assert.That(Blocked(cell), Is.True);
			Assert.That(Blocked(beside), Is.False);
			Assert.That(DefenseCoveragePlanner.InSite(preferred, anchor, yards, radius), Is.True);
			Assert.That(DefenseCoveragePlanner.InSite(beside, anchor, yards, radius), Is.True);
			Assert.That(DefenseCoveragePlanner.InSite(preferred, anchor, yards, 12), Is.EqualTo(offset == 6));
			Assert.That(DefenseCoveragePlanner.EntryValue(1, 0), Is.GreaterThan(DefenseCoveragePlanner.EntryValue(0, 1)));

			// Symmetric in both distances. The lower index wins either tie without a mask.
			var origins = new[] { preferred, beside };
			var positions = new (long X, long Y)[] { (x, 21), (x, 19) };
			bool Masked(int index) => Blocked(origins[index]);
			int Pick() => TurretSupportCA.PickUnmasked(positions, Masked, (60, 20), (20, 20), 40, 1);
			int Fallback() => TurretSupportCA.FallbackPickUnmasked(positions, Masked, (60, 20), (20, 20), 1);

			(CPos? Cell, bool Hold) FromSupport()
			{
				var chosen = Pick();
				if (chosen < 0)
					chosen = Fallback();

				return (chosen < 0 ? (CPos?)null : origins[chosen], false);
			}

			Assert.That(DefenseSiteDispatch.Support(null, FromSupport).Cell, Is.EqualTo(beside));
			Assert.That(Pick(), Is.EqualTo(1));
			Assert.That(Fallback(), Is.EqualTo(1));
			mask.Set(2, Tiles(beside));
			Assert.That(Pick(), Is.EqualTo(-1));
			Assert.That(Fallback(), Is.EqualTo(-1));
			var exhausted = DefenseSiteDispatch.Support(null, FromSupport);
			Assert.That(exhausted.Cell, Is.Null);
			Assert.That(exhausted.Hold, Is.False);

			mask.Release(2);
			Assert.That(Pick(), Is.EqualTo(1), "retry must still respect the live plan");
			mask.Release(1);
			Assert.That(Pick(), Is.Zero);
			Assert.That(Fallback(), Is.Zero);
		}
	}
}
