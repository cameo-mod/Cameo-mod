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

using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>The Demo Trap's mode switch.</summary>
	[TestFixture]
	public sealed class GeneralsDemoTrapModeTest
	{
		[Test]
		public void TheTwoOrdersPickTheirMode()
		{
			Assert.That(GeneralsDemoTrapRules.Manual(GeneralsDemoTrapRules.ManualOrder), Is.True);
			Assert.That(GeneralsDemoTrapRules.Manual(GeneralsDemoTrapRules.NearnessOrder), Is.False);
		}

		[Test]
		public void OtherOrdersLeaveTheModeAlone()
		{
			Assert.That(GeneralsDemoTrapRules.Manual("Attack"), Is.Null);
			Assert.That(GeneralsDemoTrapRules.Manual("GrantConditionOnDeploy"), Is.Null);
			Assert.That(GeneralsDemoTrapRules.Manual(""), Is.Null);
		}
	}
}
