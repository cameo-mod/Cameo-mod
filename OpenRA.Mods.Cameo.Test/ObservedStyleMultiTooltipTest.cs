#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System.Reflection;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// CRASH-TOOLTIP-01 (USER playtest E, 6v6 Imminent Destruction, t28674): a type with two conditional Tooltips made
	/// TraitInfoOrDefault&lt;TooltipInfo&gt; throw inside the fog memory. The check now walks every tooltip and fails closed.
	/// </summary>
	[TestFixture]
	public sealed class ObservedStyleMultiTooltipTest
	{
		static TooltipInfo Tooltip(PlayerRelationship generic)
		{
			var info = new TooltipInfo();
			typeof(TooltipInfo).GetField(nameof(TooltipInfo.GenericVisibility), BindingFlags.Public | BindingFlags.Instance).SetValue(info, generic);
			return info;
		}

		[Test]
		public void TwoTooltipsDoNotThrowAndAnyGenericOneHidesTheType()
		{
			var plain = new ActorInfo("twotips", Tooltip(PlayerRelationship.None), Tooltip(PlayerRelationship.None));
			Assert.That(() => ObservedStyleBotModule.HiddenFromEnemies(plain), Throws.Nothing);
			Assert.That(ObservedStyleBotModule.HiddenFromEnemies(plain), Is.False);

			var mixed = new ActorInfo("mixedtips", Tooltip(PlayerRelationship.None), Tooltip(PlayerRelationship.Enemy));
			Assert.That(ObservedStyleBotModule.HiddenFromEnemies(mixed), Is.True, "fail-closed: one generic-to-enemy tooltip hides the type");
		}

		[Test]
		public void OneOrNoTooltipKeepsTheOldAnswer()
		{
			Assert.That(ObservedStyleBotModule.HiddenFromEnemies(new ActorInfo("none")), Is.False);
			Assert.That(ObservedStyleBotModule.HiddenFromEnemies(new ActorInfo("plain", Tooltip(PlayerRelationship.None))), Is.False);
			Assert.That(ObservedStyleBotModule.HiddenFromEnemies(new ActorInfo("generic", Tooltip(PlayerRelationship.Enemy | PlayerRelationship.Neutral))), Is.True);
		}
	}
}
