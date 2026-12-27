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
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using OpenRA.Effects;
using OpenRA.GameRules;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Warheads;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class AreaDamageWarheadTest
	{
		sealed class TargetingProbe : AreaDamageWarhead
		{
			public int ActualVersus(Actor victim, HitShape shape) => DamageVersus(victim, shape, default);
		}

		[TestCase(-1)]
		[TestCase(0)]
		[TestCase(2000)]
		public void AutomaticTargetScoreUsesEffectiveDamageVersus(int heaviness)
		{
			var fixture = new OpenRA.Test.AttackGarrisonedTest.Fixture(dynamicPriority: true);
			var info = FieldLoader.Load<TargetingProbe>(new MiniYaml("", new[]
			{
				new MiniYamlNode("Heaviness", new MiniYaml(heaviness.ToString())),
				new MiniYamlNode("Versus", new MiniYaml("", new[]
				{
					new MiniYamlNode("Heavy", new MiniYaml("120")),
				})),
			}));
			((IRulesetLoaded<WeaponInfo>)info).RulesetLoaded(null, null);
			var shape = fixture.Tank.TraitsImplementing<HitShape>().Single();
			Assert.That(info.TargetingVersus(fixture.Tank, shape).CompareTo(
				new WeaponTargetScore(info.ActualVersus(fixture.Tank, shape), 1)), Is.Zero);
		}

		static Armor NewArmor(string type, bool disabled = false)
		{
			var fields = new List<MiniYamlNode> { new("Type", type) };
			if (disabled)
				fields.Add(new MiniYamlNode("RequiresCondition", "inactive"));

			return new Armor(FieldLoader.Load<ArmorInfo>(new MiniYaml("", fields)));
		}

		static TargetingProbe ArmorProbe(ArmorCombination combination)
		{
			var info = FieldLoader.Load<TargetingProbe>(new MiniYaml("", new[]
			{
				new MiniYamlNode("MultiArmorCombination", combination.ToString()),
				new MiniYamlNode("Versus", new MiniYaml("", new[]
				{
					new MiniYamlNode("Heavy", "90"),
					new MiniYamlNode("Infantry", "40"),
					new MiniYamlNode("ARMOR", "75"),
					new MiniYamlNode("HAZMAT", "106"),
					new MiniYamlNode("Shield", "0"),
				})),
			}));
			((IRulesetLoaded<WeaponInfo>)info).RulesetLoaded(null, null);
			return info;
		}

		[TestCase(ArmorCombination.Geometric, 45)]
		[TestCase(ArmorCombination.Multiply, 27)]
		[TestCase(ArmorCombination.Average, 48)]
		[TestCase(ArmorCombination.Lowest, 30)]
		[TestCase(ArmorCombination.Highest, 67)]
		public void OnlyTheLowestPlatingMultipliesTheCombinedClassRow(ArmorCombination combination, int expected)
		{
			var f = new OpenRA.Test.AttackGarrisonedTest.Fixture(dynamicPriority: true);
			var probe = ArmorProbe(combination);
			var shape = f.Tank.Trait<HitShape>();
			f.Tank.AddTrait(NewArmor("Shield", disabled: true));
			f.Tank.AddTrait(NewArmor("Unlisted"));
			Assert.That(probe.ActualVersus(f.Tank, shape), Is.EqualTo(90));

			f.Tank.AddTrait(NewArmor("HAZMAT"));
			f.Tank.AddTrait(NewArmor("Infantry"));
			f.Tank.AddTrait(NewArmor("ARMOR"));
			Assert.That(probe.ActualVersus(f.Tank, shape), Is.EqualTo(expected));
			Assert.That(probe.TargetingVersus(f.Tank, shape).CompareTo(new WeaponTargetScore(expected, 1)), Is.Zero);
		}

		[TestCase("Shield", 100)]
		[TestCase("HAZMAT", 106)]
		[TestCase("Heavy, HAZMAT", 95)]
		public void HitShapeRestrictsBothClassAndPlatingRows(string types, int expected)
		{
			var f = new OpenRA.Test.AttackGarrisonedTest.Fixture(dynamicPriority: true);
			f.Tank.AddTrait(NewArmor("HAZMAT"));
			f.Tank.AddTrait(NewArmor("ARMOR"));
			var shape = new HitShape(f.Tank, FieldLoader.Load<HitShapeInfo>(new MiniYaml("", new[]
			{
				new MiniYamlNode("ArmorTypes", types),
			})));

			Assert.That(ArmorProbe(ArmorCombination.Geometric).ActualVersus(f.Tank, shape), Is.EqualTo(expected));
		}

		public class RingIndex : DispatchProxy
		{
			public Actor[] Victims;

			protected override object Invoke(MethodInfo method, object[] args) => method.Name switch
			{
				"get_LargestActorRadius" => new WDist(100),
				"ActorsInBox" => Victims,
				_ => throw new NotSupportedException(method.Name),
			};
		}

		static Queue<Action<World>> PrepareRings(OpenRA.Test.AttackGarrisonedTest.Fixture f, params Actor[] victims)
		{
			var index = DispatchProxy.Create<IActorMap, RingIndex>();
			((RingIndex)(object)index).Victims = victims;
			typeof(World).GetProperty(nameof(World.ActorMap)).SetValue(f.World, index);
			typeof(World).GetProperty(nameof(World.WorldActor)).SetValue(f.World, f.Host);
			const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
			var pending = new Queue<Action<World>>();
			typeof(World).GetField("frameEndActions", Flags).SetValue(f.World, pending);
			typeof(World).GetField("effects", Flags).SetValue(f.World, new List<IEffect>());
			typeof(World).GetField("unpartitionedEffects", Flags).SetValue(f.World, new List<IEffect>());
			return pending;
		}

		[TestCase(0)]
		[TestCase(2)]
		public void WeightedRingsApplyInOrderAtTheirScheduledTicks(int delay)
		{
			var f = new OpenRA.Test.AttackGarrisonedTest.Fixture(dynamicPriority: true);
			var pending = PrepareRings(f, f.Tank);
			var warhead = FieldLoader.Load<AreaDamageWarhead>(new MiniYaml("", new[]
			{
				new MiniYamlNode("Damage", "100"),
				new MiniYamlNode("ValidTargets", "Vehicle"),
				new MiniYamlNode("Ticks", "3"),
				new MiniYamlNode("TickDelay", delay.ToString()),
				new MiniYamlNode("TickDamage", "1, 2, 5"),
			}));
			((IRulesetLoaded<WeaponInfo>)warhead).RulesetLoaded(null, null);
			var pos = f.Tank.CenterPosition;
			warhead.DoImpact(Target.FromPos(pos), new WarheadArgs { SourceActor = f.Host, ImpactPosition = pos });

			var health = f.Tank.Trait<Health>();
			Assert.That(health.HP, Is.EqualTo(delay == 0 ? 901 : 988), "immediately after impact");
			for (var tick = 0; tick <= 2 * delay; tick++)
			{
				foreach (var effect in f.World.Effects.ToArray())
					effect.Tick(f.World);
				while (pending.TryDequeue(out var task))
					task(f.World);

				// Three integer damage weights of 12%, 25% and 62%.
				var expected = tick < delay ? 988 : tick < 2 * delay ? 963 : 901;
				Assert.That(health.HP, Is.EqualTo(expected), $"tick {tick}");
			}

			Assert.That(f.World.Effects, Is.Empty);
		}

		sealed class RingProbe : AreaDamageWarhead
		{
			public readonly List<(Actor Victim, WarheadArgs Args)> Hits = [];

			protected override void InflictPrimaryDamage(Actor victim, Actor firedBy, HitShape shape, WarheadArgs args)
			{
				Hits.Add((victim, args));
				base.InflictPrimaryDamage(victim, firedBy, shape, args);
			}
		}

		[Test]
		public void ExpandingRingsPreserveFirstContactAndIndependentModifiersForBothDamageParts()
		{
			var f = new OpenRA.Test.AttackGarrisonedTest.Fixture(dynamicPriority: true);
			var pos = f.Tank.CenterPosition;
			var ally = f.Create("tank", f.Own, pos);
			var late = f.Create("tank", f.Enemy, pos + new WVec(240, 0, 0));
			PrepareRings(f, f.Tank, ally, late);
			var warhead = FieldLoader.Load<RingProbe>(new MiniYaml("", new[]
			{
				new MiniYamlNode("Damage", "200"),
				new MiniYamlNode("ValidTargets", "Vehicle"),
				new MiniYamlNode("Ticks", "2"),
				new MiniYamlNode("MaxRadius", "200"),
				new MiniYamlNode("Range", "0, 300"),
				new MiniYamlNode("Falloff", "100, 100"),
				new MiniYamlNode("PercentageScale", "100000"),
				new MiniYamlNode("PercentageSpread", "100"),
			}));
			((IRulesetLoaded<WeaponInfo>)warhead).RulesetLoaded(null, null);
			var args = new WarheadArgs { SourceActor = f.Host, ImpactPosition = pos, DamageModifiers = [80, 125] };
			warhead.DoImpact(Target.FromPos(pos), args);

			var hits = warhead.Hits;
			Assert.That(hits.Select(h => h.Victim), Is.EqualTo(new[] { f.Tank, ally, f.Tank, ally, late }));
			Assert.That(hits.Select(h => h.Args is LaterRingArgs), Is.EqualTo(new[] { false, false, true, true, false }));
			Assert.That(hits.Select(h => h.Args.DamageModifiers).Distinct().Count(), Is.EqualTo(hits.Count));
			Assert.That(hits[0].Args.DamageModifiers, Is.EqualTo(new[] { 80, 125, 100, 50 }));
			Assert.That(hits[1].Args.DamageModifiers, Is.EqualTo(new[] { 80, 125, 100, 50, 50 }));
			Assert.That(args.DamageModifiers, Is.EqualTo(new[] { 80, 125 }));
			Assert.That(f.Tank.Trait<Health>().HP, Is.EqualTo(790));
			Assert.That(ally.Trait<Health>().HP, Is.EqualTo(896));
			Assert.That(late.Trait<Health>().HP, Is.EqualTo(895));
		}

		[TestCase(1001, 75, 123, 17, 80, 10000, 1)]
		[TestCase(2000000000, 150, 100, 100, 200, 10000, 60000000)]
		[TestCase(2000000000, 150, 100, 100, 200, 100, int.MaxValue)]
		[TestCase(68371, 100, 83, 177, 0, 200, 0)]
		[TestCase(101, 50, 100, 100, 100, 25, 200)]
		[TestCase(1, 50, 200, 100, 100, 100, 1)]
		public void PercentageTailPreservesOrderAndBothTruncations(
			int health, int first, int second, int units, int versus, int denominator, int expected)
		{
			Assert.That(AreaDamageWarhead.ShareOfHealth(health, [first, second], denominator, units, versus), Is.EqualTo(expected));
		}

		[TestCase(2010, 10000, 101)]
		[TestCase(240000, 10000, 12000)]
		[TestCase(300000, 10000, 15000)]
		[TestCase(600000, 10000, 30000)]
		public void FoldedPercentageUsesWideIntermediate(int damage, int scale, int expected)
		{
			Assert.That(AreaDamageWarhead.FoldedPercentageUnits(damage, scale), Is.EqualTo(expected));
		}

		[Test]
		public void PercentageDenominatorUsesWideIntermediate()
		{
			Assert.That(
				AreaDamageWarhead.ApplyPercentageDenominator(1125000000, 200),
				Is.EqualTo(562500000));
		}

		[TestCase(101, 100, 101)]
		[TestCase(101, 300, 33)]
		public void PercentageDenominatorPreservesFastPathAndTruncation(
			int damage, int denominator, int expected)
		{
			Assert.That(
				AreaDamageWarhead.ApplyPercentageDenominator(damage, denominator),
				Is.EqualTo(expected));
		}

		[Test]
		public void DamageStateScalingUsesWideIntermediate()
		{
			Assert.That(AreaDamageWarhead.ScaleDamage(1200000000, 150), Is.EqualTo(1800000000));
		}

		[TestCase(-101, 50, -50)]
		[TestCase(101, -50, -50)]
		public void DamageStateScalingTruncatesSignedValuesTowardZero(
			int damage, int percentage, int expected)
		{
			Assert.That(AreaDamageWarhead.ScaleDamage(damage, percentage), Is.EqualTo(expected));
		}

		[Test]
		public void FinalRuntimeValuesRemainCheckedInt32()
		{
			Assert.Throws<System.OverflowException>(() =>
				AreaDamageWarhead.FoldedPercentageUnits(int.MaxValue, int.MaxValue));
			Assert.Throws<System.OverflowException>(() =>
				AreaDamageWarhead.ApplyPercentageDenominator(int.MaxValue, 1));
			Assert.Throws<System.OverflowException>(() =>
				AreaDamageWarhead.ScaleDamage(int.MaxValue, 101));
		}
	}
}
