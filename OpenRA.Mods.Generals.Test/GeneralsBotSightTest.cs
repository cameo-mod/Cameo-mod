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

using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	[TestFixture]
	public class GeneralsBotSightTest
	{
		static readonly Dictionary<string, int> Cash = new() { { "gla", 3500 }, { "usa", 4000 } };

		[Test]
		public void OneGiftPerExpansionFromTheRules()
		{
			// the order carries no amount: the rules decide it
			Assert.That(GeneralsSkillSetBotModule.Gift(Cash, "usa_normal", 0, 0, 500), Is.EqualTo(4000));

			// a second order without a new supply line building pays nothing
			Assert.That(GeneralsSkillSetBotModule.Gift(Cash, "usa_normal", 1, 500, 500), Is.Zero);
			Assert.That(GeneralsSkillSetBotModule.Gift(Cash, "usa_normal", 1, 500, 0), Is.Zero);

			// after a new one it pays once
			Assert.That(GeneralsSkillSetBotModule.Gift(Cash, "usa_normal", 1, 500, 901), Is.EqualTo(4000));
			Assert.That(GeneralsSkillSetBotModule.Gift(Cash, "usa_normal", 2, 901, 901), Is.Zero);
			Assert.That(GeneralsSkillSetBotModule.Gift(Cash, "china_normal", 0, 0, 1), Is.Zero);
			Assert.That(GeneralsSkillSetBotModule.Gift(Cash, null, 0, 0, 1), Is.Zero);
		}

		[Test]
		public void BuildingsStayUntilTheirSpotIsSeenEmpty()
		{
			Assert.That(GeneralsSightings.Forget(true, false, false, 100000), Is.False);
			Assert.That(GeneralsSightings.Forget(true, false, true, 50), Is.True);
			Assert.That(GeneralsSightings.Forget(true, true, true, 0), Is.False);
			Assert.That(GeneralsSightings.Forget(false, false, true, GeneralsSightings.UnitMemory), Is.False);
			Assert.That(GeneralsSightings.Forget(false, false, false, GeneralsSightings.UnitMemory + 1), Is.True);
		}

		[Test]
		public void ASeenUnitShowsItsGeneral()
		{
			Assert.That(GeneralsSightings.Reveals("gla_toxintractor", new string[] { null }, new[] { "~gla_toxingeneral" }, "gla_toxingeneral"), Is.True);
			Assert.That(GeneralsSightings.Reveals("gla_palace", new[] { "techcenter" }, null, "techcenter"), Is.True);
			Assert.That(GeneralsSightings.Reveals("gla_palace", new string[] { null }, null, "gla_palace"), Is.True);
			Assert.That(GeneralsSightings.Reveals("gla_rebel", new string[] { null }, new[] { "!gla_toxingeneral" }, "gla_toxingeneral"), Is.False);
		}
	}
}
