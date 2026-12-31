#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	[TestFixture]
	public class HoldFireWhileHiddenTest
	{
		[Test]
		public void OnlyAnIdleHiddenUnprovokedUnitHoldsFire()
		{
			Assert.That(GeneralsHoldFireWhileHidden.HoldsFire(false, true, true, 0), Is.True);
			Assert.That(GeneralsHoldFireWhileHidden.HoldsFire(false, false, true, 0), Is.False);
			Assert.That(GeneralsHoldFireWhileHidden.HoldsFire(false, true, false, 0), Is.False);
			Assert.That(GeneralsHoldFireWhileHidden.HoldsFire(false, true, true, 1), Is.False);
			Assert.That(GeneralsHoldFireWhileHidden.HoldsFire(true, true, true, 0), Is.False);
		}

		[Test]
		public void TheFirstHitOnAHiddenUnitIsHandedToAutoTargetOnceMore()
		{
			Assert.That(GeneralsHoldFireWhileHidden.HandsHitBack(0, 75), Is.True);
			Assert.That(GeneralsHoldFireWhileHidden.HandsHitBack(40, 75), Is.False, "already provoked: AutoTarget was not held");
			Assert.That(GeneralsHoldFireWhileHidden.HandsHitBack(0, 0), Is.False, "Sentry Drones stay quiet");
		}

		static MiniYamlNode[] Actor(string file, string actor)
		{
			var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "generals", file));
			return MiniYaml.FromString(text, file).Where(n => n.Key == actor).SelectMany(n => n.Value.Nodes).ToArray();
		}

		[Test]
		public void JarmenKellAndTheToxinRebelHoldFireUntilOrdered()
		{
			// Jarmen Kell carries the trait himself; the Toxin Rebel takes it from the Rebel and keeps it
			Assert.That(Actor("holdfire.yaml", "gla_jarmenkell").Select(n => n.Key), Does.Contain("GeneralsHoldFireWhileHidden"));
			Assert.That(Actor("holdfire.yaml", "gla_rebel").Select(n => n.Key), Does.Contain("GeneralsHoldFireWhileHidden"));
			Assert.That(Actor("gla-infantry.yaml", "gla_toxinrebel").Where(n => n.Key == "Inherits").Select(n => n.Value.Value), Does.Contain("gla_rebel"));
			Assert.That(Actor("holdfire.yaml", "gla_toxinrebel").Concat(Actor("gla-infantry.yaml", "gla_toxinrebel")).Select(n => n.Key),
				Does.Not.Contain("-GeneralsHoldFireWhileHidden"));

			// hidden and without an order it picks no target; with an order (no longer idle) it fires
			Assert.That(GeneralsHoldFireWhileHidden.HoldsFire(false, true, true, 0), Is.True);
			Assert.That(GeneralsHoldFireWhileHidden.HoldsFire(false, false, true, 0), Is.False);
		}
	}
}
