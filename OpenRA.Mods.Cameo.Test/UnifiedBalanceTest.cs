#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License as
 * published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.GameRules;
using OpenRA.Mods.Cameo.Warheads;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class UnifiedBalanceTest
	{
		// W, the target's one or two types T, C, the layer percentage, armor, damage, over time, damage dealt.
		[TestCase(25, 25, 25, 25, 25, 30, 4000, false, 469)]
		[TestCase(59, 195, 73, 100, 89, 40, 8000, false, 4685)]
		[TestCase(100, 100, 100, 100, 100, 100, 4000, false, 1000)]
		[TestCase(169, 80, 400, 50, 115, 75, 9, false, 1)]
		[TestCase(99, 99, 99, 269, 138, 75, 100, false, 13)]
		[TestCase(165, 101, 50, 333, 157, 75, 3600, false, 2479)]
		[TestCase(71, 250, 250, 71, 108, 10, 250000, false, 245354)]
		[TestCase(100, 99, 99, 280, 140, 0, 37171, true, 52039)]
		[TestCase(333, 71, 101, 101, 142, 75, 999, true, 810)]
		[TestCase(169, 36, 36, 59, 71, 20, 4000, true, 2366)]
		[TestCase(125, 280, 280, 36, 108, 100, 3600, true, 1944)]
		public void LayersAndArmor(int w, int t1, int t2, int c, int percent, int armor, int damage, bool overTime, int dealt)
		{
			var v = UnifiedBalance.Percent(w, t1, t2, c);
			Assert.That(v, Is.EqualTo(percent * 100));
			Assert.That(UnifiedBalance.Layered((Int128)damage * 1000000, v, armor, overTime, 10 * armor, out _), Is.EqualTo(dealt));
		}

		[Test]
		public void TheFixedPartIsTakenOncePerImpact()
		{
			// 89% of 8000 is 7120; divided by 1.4 that is 5085, and the impact loses 400 once.
			var first = UnifiedBalance.Layered((Int128)8000 * 1000000, 8900, 40, false, 400, out var left);
			var second = UnifiedBalance.Layered((Int128)8000 * 1000000, 8900, 40, false, left, out _);
			Assert.That(first, Is.EqualTo(4685));
			Assert.That(second, Is.EqualTo(5085));
		}

		[Test]
		public void WithoutTheWorldTraitNothingChanges()
		{
			var world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			Set(world, "TraitDict", Activator.CreateInstance(typeof(World).Assembly.GetType("OpenRA.TraitDictionary", true), true));
			var worldActor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			Set(worldActor, "World", world);
			Set(world, "WorldActor", worldActor);

			var args = new WarheadArgs { SourceActor = worldActor };
			Assert.That(UnifiedBalance.IsOn(worldActor), Is.False);
			Assert.That(UnifiedBalance.Versus(worldActor, new Dictionary<string, int> { { "Heavy", 50 } }, args, out _), Is.False);
			Assert.That(UnifiedBalance.Final(worldActor, worldActor, args, 10000), Is.EqualTo(10000));
		}

		static void Set(object target, string name, object value)
		{
			const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
			var type = target.GetType();
			var field = type.GetField(name, Flags) ?? type.GetField($"<{name}>k__BackingField", Flags);
			field.SetValue(target, value);
		}
	}
}
