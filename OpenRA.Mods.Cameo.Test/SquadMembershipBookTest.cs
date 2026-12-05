#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits.BotModules.Squads;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// UBA-SQUAD-01 S1: the squad membership book as a shadow of the unit lists. Pure: units are ids, containers are
	/// plain objects. It records and counts; it never repairs.
	/// </summary>
	[TestFixture]
	public class SquadMembershipBookTest
	{
		sealed class Box
		{
			public readonly string Name;
			public Box(string name) { Name = name; }
		}

		static readonly Box Pool = new("pool");
		static readonly Box A = new("a");
		static readonly Box B = new("b");

		[Test]
		public void AnAddIsNewThenSameAndARemoveEndsIt()
		{
			var book = new SquadMembershipBook<uint, Box>();
			Assert.That(book.Add(1, A), Is.EqualTo(SquadMemberAddKind.New));
			Assert.That(book.Add(1, A), Is.EqualTo(SquadMemberAddKind.Same), "a set per container: the second add holds it once");
			Assert.That(book.ContainerCount(1), Is.EqualTo(1));
			Assert.That(book.TryGet(1, out var held) && ReferenceEquals(held, A));
			Assert.That(book.Remove(1, B), Is.False, "b never held it");
			Assert.That(book.Remove(1, A), Is.True);
			Assert.That(book.Remove(1, A), Is.False);
			Assert.That(book.Count, Is.EqualTo(0));
			Assert.That(book.Adds, Is.EqualTo(2));
			Assert.That(book.Removes, Is.EqualTo(1));
			Assert.That(book.Doubles, Is.EqualTo(0));
		}

		[Test]
		public void AMoveWrittenAsAddThenRemoveIsADoubleForOneStepAndIsNotRepaired()
		{
			// Today's code moves a unit with two list writes (squad add, then pool remove): the book sees the overlap.
			var book = new SquadMembershipBook<uint, Box>();
			book.Add(7, Pool);
			Assert.That(book.Add(7, A), Is.EqualTo(SquadMemberAddKind.Double));
			Assert.That(book.DoubledNow, Is.EqualTo(1));
			Assert.That(book.Contains(7, Pool) && book.Contains(7, A), "shadow only: both stay recorded");
			Assert.That(book.Remove(7, Pool), Is.True);
			Assert.That(book.DoubledNow, Is.EqualTo(0));
			Assert.That(book.TryGet(7, out var held) && ReferenceEquals(held, A), "the remaining holder becomes the first");
			Assert.That(book.Doubles, Is.EqualTo(1), "the cumulative count keeps the overlap");
		}

		[Test]
		public void AMoveWrittenAsRemoveThenAddIsNeverADouble()
		{
			var book = new SquadMembershipBook<uint, Box>();
			book.Add(7, Pool);
			book.Remove(7, Pool);
			Assert.That(book.Add(7, A), Is.EqualTo(SquadMemberAddKind.New));
			Assert.That(book.Doubles, Is.EqualTo(0));
		}

		[Test]
		public void AThirdContainerAndRemovalFromTheMiddleKeepTheOthers()
		{
			var book = new SquadMembershipBook<uint, Box>();
			book.Add(3, Pool);
			book.Add(3, A);
			book.Add(3, B);
			Assert.That(book.Add(3, B), Is.EqualTo(SquadMemberAddKind.Same));
			Assert.That(book.ContainerCount(3), Is.EqualTo(3));
			Assert.That(book.Doubles, Is.EqualTo(2));
			Assert.That(book.Remove(3, A), Is.True);
			Assert.That(book.Contains(3, Pool) && book.Contains(3, B) && !book.Contains(3, A));
			Assert.That(book.Remove(3, Pool), Is.True);
			Assert.That(book.TryGet(3, out var held) && ReferenceEquals(held, B));
			Assert.That(book.DoubledNow, Is.EqualTo(0));
		}

		[Test]
		public void ClearEmptiesOneContainerOnly()
		{
			var book = new SquadMembershipBook<uint, Box>();
			book.Add(1, A);
			book.Add(2, A);
			book.Add(3, B);
			book.Add(2, B);
			Assert.That(book.Clear(A), Is.EqualTo(2));
			Assert.That(book.Contains(1, A) || book.Contains(2, A), Is.False);
			Assert.That(book.Contains(2, B) && book.Contains(3, B));
			Assert.That(book.Count, Is.EqualTo(2));
			Assert.That(book.Clear(A), Is.EqualTo(0));
		}

		[Test]
		public void ForgetDropsAUnitEverywhere()
		{
			var book = new SquadMembershipBook<uint, Box>();
			book.Add(5, Pool);
			book.Add(5, A);
			Assert.That(book.Forget(5), Is.EqualTo(2));
			Assert.That(book.ContainerCount(5), Is.EqualTo(0));
			Assert.That(book.DoubledNow, Is.EqualTo(0));
			Assert.That(book.Forget(5), Is.EqualTo(0));
		}

		[Test]
		public void MismatchesCountsBothDirections()
		{
			var book = new SquadMembershipBook<uint, Box>();
			book.Add(1, A);
			book.Add(2, A);
			book.Add(9, B);
			Assert.That(book.Mismatches(A, new uint[] { 1, 2 }), Is.EqualTo(0));
			Assert.That(book.Mismatches(A, new uint[] { 2, 1, 1 }), Is.EqualTo(0), "order and repeats do not matter");
			Assert.That(book.Mismatches(A, new uint[] { 1, 2, 3 }), Is.EqualTo(1), "3 was written past the book");
			Assert.That(book.Mismatches(A, new uint[] { 1 }), Is.EqualTo(1), "2 was removed past the book");
			Assert.That(book.Mismatches(A, new uint[] { 3 }), Is.EqualTo(3));
			Assert.That(book.Mismatches(B, new uint[] { 9 }), Is.EqualTo(0));
		}

		[Test]
		public void ARandomSequenceMatchesAModelOfPlainSets()
		{
			// The book against the simplest model there is: one set of ids per container. Fixed seed.
			var rng = new Random(20261205);
			var boxes = new[] { Pool, A, B };
			var model = boxes.ToDictionary(b => b, _ => new HashSet<uint>());
			var book = new SquadMembershipBook<uint, Box>();
			for (var step = 0; step < 20000; step++)
			{
				var box = boxes[rng.Next(boxes.Length)];
				var id = (uint)rng.Next(40);
				switch (rng.Next(10))
				{
					case 0:
						Assert.That(book.Clear(box), Is.EqualTo(model[box].Count));
						model[box].Clear();
						break;
					case 1:
						Assert.That(book.Forget(id), Is.EqualTo(boxes.Count(b => model[b].Remove(id))));
						break;
					case 2:
					case 3:
					case 4:
						Assert.That(book.Remove(id, box), Is.EqualTo(model[box].Remove(id)));
						break;
					default:
						var others = boxes.Any(b => b != box && model[b].Contains(id));
						var expected = !model[box].Add(id) ? SquadMemberAddKind.Same : others ? SquadMemberAddKind.Double : SquadMemberAddKind.New;
						Assert.That(book.Add(id, box), Is.EqualTo(expected));
						break;
				}

				if (step % 500 != 0)
					continue;

				foreach (var b in boxes)
					Assert.That(book.Mismatches(b, model[b]), Is.EqualTo(0));

				var all = new HashSet<uint>(boxes.SelectMany(b => model[b]));
				Assert.That(book.Count, Is.EqualTo(all.Count));
				Assert.That(book.DoubledNow, Is.EqualTo(all.Count(i => boxes.Count(b => model[b].Contains(i)) > 1)));
				foreach (var i in all)
					Assert.That(book.ContainerCount(i), Is.EqualTo(boxes.Count(b => model[b].Contains(i))));
			}
		}
	}
}
