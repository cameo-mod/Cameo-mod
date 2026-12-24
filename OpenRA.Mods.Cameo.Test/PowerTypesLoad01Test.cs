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
using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.GameRules;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class PowerTypesLoad01Test
	{
		static PowerInfo Power(int amount, string condition = null)
		{
			var info = new PowerInfo();
			typeof(PowerInfo).GetField(nameof(PowerInfo.Amount)).SetValue(info, amount);
			if (condition != null)
				FieldLoader.LoadFieldOrProperty(info, nameof(PowerInfo.RequiresCondition), condition);

			return info;
		}

		static Ruleset Rules(params ActorInfo[] items)
		{
			var actors = new Dictionary<string, ActorInfo>(StringComparer.Ordinal);
			foreach (var item in items)
				actors.Add(item.Name, item);

			return new Ruleset(actors, new Dictionary<string, WeaponInfo>(), null, null, null, null, null, null);
		}

		[Test]
		public void GrossSupplyIncludesMixedAndNonBuildingSourcesWithTheirDefaultConditions()
		{
			var rules = Rules(
				new ActorInfo("plain"),
				new ActorInfo("zero", Power(0)),
				new ActorInfo("drain", Power(-200)),
				new ActorInfo("upgradeonly", Power(200, "upgrade")),
				new ActorInfo("mixed", Power(-100), Power(100)),
				new ActorInfo("negative", Power(2), Power(-50)),
				new ActorInfo("twins", Power(1), Power(2)),
				new ActorInfo("late", Power(7, "!upgrade")));

			var types = BaseBuilderBotModuleCA.PowerSourcesAtLoad(rules);
			Assert.That(types, Is.EquivalentTo(new[] { "mixed", "negative", "twins", "late" }));
			Assert.That(types.Contains("LATE"), Is.False);
			foreach (var item in rules.Actors.Values)
				Assert.That(types.Contains(item.Name), Is.EqualTo(PowerArbiter.PowerChange(item).Supply > 0), item.Name);
		}

		[Test]
		public void SameRulesShareOneSnapshotAndAnotherRulesetCanReverseTheSameName()
		{
			var first = Rules(new ActorInfo("source", Power(10)));
			var second = Rules(new ActorInfo("source", Power(-10)));
			var types = BaseBuilderBotModuleCA.PowerSourcesAtLoad(first);
			Assert.That(BaseBuilderBotModuleCA.PowerSourcesAtLoad(first), Is.SameAs(types));
			Assert.That(BaseBuilderBotModuleCA.PowerSourcesAtLoad(second), Is.Empty);
			Assert.That(types.Contains("source"), Is.True);
		}
	}
}
