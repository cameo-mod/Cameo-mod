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

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Support;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class UpgradeRoleIndex01Test
	{
		[TestCase("WithIdleOverlayInfo", true)]
		[TestCase("WithRangeCircleInfo", true)]
		[TestCase("ActorStatValuesInfo", true)]
		[TestCase("ArmamentInfo", false)]
		public void DrawingIsNotAnAbility(string type, bool visual)
		{
			Assert.That(UpgradeRoleIndexCA.Visual(type), Is.EqualTo(visual));
		}

		[TestCase("first && !second", "first", true)]
		[TestCase("first && !second", "second", false)]
		[TestCase("air && first", "first", true)]
		[TestCase("ground", "air", false)]
		public void RequiresPositiveEdge(string expression, string name, bool enabled)
		{
			Assert.That(UpgradeRoleIndexCA.Enables(new BooleanExpression(expression), name), Is.EqualTo(enabled));
		}
	}
}
