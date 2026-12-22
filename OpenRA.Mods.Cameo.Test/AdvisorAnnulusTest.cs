#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class AdvisorAnnulusTest
	{
		[TestCase(6, 6, false, false, false)]
		[TestCase(0, 0, false, true, false)]
		[TestCase(11, 11, false, true, false)]
		[TestCase(11, 11, true, true, false)]
		[TestCase(6, 6, false, true, true)]
		public void EntireOrderedDomainAndFirstTie(int x, int y, bool invalid, bool bufferOn, bool blockAll)
		{
			var info = new BuildingInfo();
			typeof(BuildingInfo).GetField(nameof(BuildingInfo.Footprint)).SetValue(info,
				new Dictionary<CVec, FootprintCellType>
				{
					[new CVec(1, 0)] = FootprintCellType.Occupied,
					[new CVec(0, 0)] = FootprintCellType.OccupiedPassable,
					[new CVec(1, 1)] = FootprintCellType.OccupiedUntargetable,
					[new CVec(0, 1)] = FootprintCellType.Empty,
					[new CVec(0, 2)] = FootprintCellType.OccupiedPassableTransitOnly
				}.ToFrozenDictionary());
			var footprint = info.Tiles(CPos.Zero).Select(t => t - CPos.Zero).ToArray();
			var center = new CPos(x, y);
			var buffer = bufferOn ? new HashSet<CPos> { new CPos(1, 1), new CPos(10, 10) } : null;
			bool Inside(CPos t) => t.X >= 0 && t.Y >= 0 && t.X < 12 && t.Y < 12;
			var offsets = from dx in Enumerable.Range(-6, 13)
				from dy in Enumerable.Range(-6, 13)
				let d = new CVec(dx, dy)
				where d.LengthSquared > 0 && d.LengthSquared <= 36 && Inside(center + d)
				orderby d.LengthSquared, d.GetHashCode(), dx, dy
				select d;
			var trace = new List<(int, CPos, CPos)>();
			bool Can(CPos tile, CPos origin)
			{
				trace.Add((1, tile, origin));
				return Inside(tile) && !blockAll && tile != new CPos(3, 4);
			}

			bool Close(CPos cell)
			{
				trace.Add((2, cell, cell));
				return cell.X != 2;
			}

			bool Ring(CPos cell)
			{
				trace.Add((3, cell, cell));
				return cell.Y != 3;
			}

			var old = new List<CPos>();
			foreach (var d in offsets)
			{
				var c = center + d;
				if ((invalid || info.Tiles(c).All(t => Can(t, c))) && Close(c)
					&& (buffer == null || invalid || !info.Tiles(c).Any(buffer.Contains)) && Ring(c))
					old.Add(c);
			}

			var expected = trace.ToArray();
			trace.Clear();
			var actual = new List<CPos>();
			Func<CPos, CPos, bool> check = Can;
			foreach (var d in offsets)
			{
				var c = center + d;
				if (BaseBuilderQueueEvalCA.AdvisorCanPlace(c, footprint, invalid, check) && Close(c)
					&& !BaseBuilderQueueEvalCA.AdvisorBuffered(c, footprint, invalid, buffer) && Ring(c))
					actual.Add(c);
			}

			Assert.That(trace, Is.EqualTo(expected));
			Assert.That(actual, Is.EqualTo(old));
			if (!bufferOn)
				Assert.That(old.Count(c => (c - center).LengthSquared == 1), Is.EqualTo(4));
			if (blockAll)
				Assert.That(actual, Is.Empty);

			CPos? Pick(List<CPos> cells) => cells.Count == 0 ? null : cells.OrderBy(c => (c - center).LengthSquared).First();
			Assert.That(Pick(actual), Is.EqualTo(Pick(old)));
		}
	}
}
