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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// SHARED-INDEX-01 (BOT-WORLD-MODEL-01 step 2): the world-free core of the shared own-asset index. Behaviour tests on the pure class.
	[TestFixture]
	public sealed class OwnAssetIndexCoreTest
	{
		const OwnAssetClass RefineryBuilding = OwnAssetClass.Building | OwnAssetClass.Refinery;

		[Test]
		public void TheClassCountMatchesTheEnum()
		{
			var flags = Enum.GetValues<OwnAssetClass>().Where(c => c != OwnAssetClass.None).ToArray();
			Assert.That(flags.Length, Is.EqualTo(OwnAssetIndexCore<string>.ClassCount));
			Assert.That(flags.Select(f => (int)f), Is.EqualTo(Enumerable.Range(0, flags.Length).Select(i => 1 << i)), "every class is one bit, with no gap");
		}

		[Test]
		public void AnActorIsListedUnderEachOfItsClassesInActorIdOrder()
		{
			var index = new OwnAssetIndexCore<string>();
			index.Add(30, RefineryBuilding, "ref30");
			index.Add(10, OwnAssetClass.Building, "pow10");
			index.Add(20, RefineryBuilding, "ref20");
			index.Add(5, OwnAssetClass.Harvester, "harv5");

			Assert.That(index.Of(OwnAssetClass.Building), Is.EqualTo(new[] { "pow10", "ref20", "ref30" }));
			Assert.That(index.Of(OwnAssetClass.Refinery), Is.EqualTo(new[] { "ref20", "ref30" }));
			Assert.That(index.Of(OwnAssetClass.Harvester), Is.EqualTo(new[] { "harv5" }));
			Assert.That(index.Of(OwnAssetClass.Mcv), Is.Empty);
			Assert.That(index.Count, Is.EqualTo(4), "an actor in two classes counts once");
			Assert.That(index.CountOf(OwnAssetClass.Building), Is.EqualTo(3));
			Assert.That(index.ClassesOf(20), Is.EqualTo(RefineryBuilding));
			Assert.That(index.ClassesOf(99), Is.EqualTo(OwnAssetClass.None));
		}

		[Test]
		public void OnlyASingleClassCanBeAsked()
		{
			var index = new OwnAssetIndexCore<string>();
			index.Add(1, RefineryBuilding, "ref");
			Assert.That(index.Of(RefineryBuilding), Is.Empty, "two flags are not one list");
			Assert.That(index.Of(OwnAssetClass.None), Is.Empty);
			Assert.That(index.CountOf(RefineryBuilding), Is.EqualTo(0));
			Assert.That(index.Of((OwnAssetClass)(1 << 20)), Is.Empty, "an unknown bit has no list");
		}

		[Test]
		public void ARemoveDropsTheActorFromEveryClassAndAnUnknownIdChangesNothing()
		{
			var index = new OwnAssetIndexCore<string>();
			index.Add(1, RefineryBuilding, "ref");
			index.Add(2, OwnAssetClass.Building, "pow");
			var version = index.Version;

			Assert.That(index.Remove(7), Is.False);
			Assert.That(index.Version, Is.EqualTo(version), "nothing changed");

			Assert.That(index.Remove(1), Is.True);
			Assert.That(index.Of(OwnAssetClass.Building), Is.EqualTo(new[] { "pow" }));
			Assert.That(index.Of(OwnAssetClass.Refinery), Is.Empty);
			Assert.That(index.Version, Is.Not.EqualTo(version));
		}

		[Test]
		public void AnOwnerChangeIsARemoveInOneIndexAndAnAddInTheOther()
		{
			// The engine removes a captured actor from the world and adds it back under the new owner: each bot's trait forwards its own half.
			var loser = new OwnAssetIndexCore<string>();
			var winner = new OwnAssetIndexCore<string>();
			loser.Add(40, RefineryBuilding, "ref");

			loser.Remove(40);
			winner.Add(40, RefineryBuilding, "ref");

			Assert.That(loser.Count, Is.EqualTo(0));
			Assert.That(winner.Of(OwnAssetClass.Refinery), Is.EqualTo(new[] { "ref" }));
		}

		[Test]
		public void AddingAKnownIdReplacesItAndAnActorOfNoClassIsNotIndexed()
		{
			var index = new OwnAssetIndexCore<string>();
			index.Add(1, RefineryBuilding, "old");
			index.Add(1, OwnAssetClass.Building | OwnAssetClass.Power, "new");

			Assert.That(index.Of(OwnAssetClass.Building), Is.EqualTo(new[] { "new" }));
			Assert.That(index.Of(OwnAssetClass.Refinery), Is.Empty, "the old class is gone");
			Assert.That(index.Of(OwnAssetClass.Power), Is.EqualTo(new[] { "new" }));

			index.Add(2, OwnAssetClass.None, "crate");
			Assert.That(index.Count, Is.EqualTo(1));

			index.Add(1, OwnAssetClass.None, "new");
			Assert.That(index.Count, Is.EqualTo(0), "re-adding with no class removes the entry");
		}

		[Test]
		public void TheVersionChangesWithEveryRealChangeAndClearEmptiesEveryList()
		{
			var index = new OwnAssetIndexCore<string>();
			var v0 = index.Version;
			index.Clear();
			Assert.That(index.Version, Is.EqualTo(v0), "clearing an empty index changes nothing");

			index.Add(1, OwnAssetClass.Combat, "tank");
			var v1 = index.Version;
			Assert.That(v1, Is.Not.EqualTo(v0));

			index.Clear();
			Assert.That(index.Version, Is.Not.EqualTo(v1));
			Assert.That(index.Count, Is.EqualTo(0));
			Assert.That(index.Of(OwnAssetClass.Combat), Is.Empty);
		}

		[Test]
		public void ReconcileRepairsMissedEventsAndCountsThem()
		{
			var index = new OwnAssetIndexCore<string>();
			index.Add(1, OwnAssetClass.Building, "pow");
			index.Add(2, RefineryBuilding, "ref");
			index.Add(3, OwnAssetClass.Harvester, "dead");

			// Truth: 1 is right, 2 is really only a building, 4 was never added, 3 is gone, 9 was never there.
			var truth = new List<(uint, OwnAssetClass, string)> { (1, OwnAssetClass.Building, "pow"), (2, OwnAssetClass.Building, "ref"), (4, OwnAssetClass.Mcv, "mcv") };
			var wrong = index.Reconcile(truth, new uint[] { 3, 9 });

			Assert.That(wrong, Is.EqualTo(3), "wrong class on 2, missing 4, stale 3");
			Assert.That(index.Of(OwnAssetClass.Building), Is.EqualTo(new[] { "pow", "ref" }));
			Assert.That(index.Of(OwnAssetClass.Refinery), Is.Empty);
			Assert.That(index.Of(OwnAssetClass.Mcv), Is.EqualTo(new[] { "mcv" }));
			Assert.That(index.Of(OwnAssetClass.Harvester), Is.Empty);
			Assert.That(index.Reconcile(truth, new uint[] { 3, 9 }), Is.EqualTo(0), "a second pass finds nothing");
		}

		[Test]
		public void TheListsMatchABruteForceModelUnderManyAddsAndRemoves()
		{
			var index = new OwnAssetIndexCore<uint>();
			var model = new Dictionary<uint, OwnAssetClass>();
			var rng = new Random(20261210);
			for (var step = 0; step < 5000; step++)
			{
				var id = (uint)rng.Next(1, 300);
				if (rng.Next(3) == 0)
				{
					Assert.That(index.Remove(id), Is.EqualTo(model.Remove(id)));
					continue;
				}

				var classes = (OwnAssetClass)rng.Next(0, 1 << OwnAssetIndexCore<uint>.ClassCount);
				index.Add(id, classes, id);
				if (classes == OwnAssetClass.None)
					model.Remove(id);
				else
					model[id] = classes;
			}

			Assert.That(index.Count, Is.EqualTo(model.Count));
			for (var i = 0; i < OwnAssetIndexCore<uint>.ClassCount; i++)
			{
				var single = (OwnAssetClass)(1 << i);
				var expected = model.Where(kv => (kv.Value & single) != 0).Select(kv => kv.Key).OrderBy(k => k).ToArray();
				Assert.That(index.Of(single), Is.EqualTo(expected), single.ToString());
			}
		}
	}
}
