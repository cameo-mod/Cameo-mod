#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Linq;
using NUnit.Framework;
using OpenRA;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// FRAGILE-TEMPLATE-01 (Orchestrator 12-10): fragile = BotFragile marker AND Building AND a Buildable in a player queue.
	/// A neutral derrick (no Buildable) and a unit (no Building) that carry the marker are not fragile.
	/// </summary>
	[TestFixture]
	public class FragileRuleTest
	{
		static BuildableInfo Buildable(string queue) =>
			FieldLoader.Load<BuildableInfo>(MiniYaml.FromString("buildable:\n\tQueue: " + queue, "t").Single().Value);

		[Test]
		public void NeutralDerrickWithTheMarkerIsNotFragile()
		{
			var derrick = new ActorInfo("oilb", new BotFragileInfo(), new BuildingInfo());
			Assert.That(BotFragileRule.IsFragile(derrick), Is.False, "a neutral oil derrick is never built, so it is not fragile");
		}

		[Test]
		public void UnitWithTheMarkerIsNotFragile()
		{
			var unit = new ActorInfo("zombie.squad", new BotFragileInfo(), Buildable("Infantry"));
			Assert.That(BotFragileRule.IsFragile(unit), Is.False, "a unit has no Building trait, so the marker does not make it fragile");
		}

		[Test]
		public void NullQueueUpgradeStateIsNotFragile()
		{
			var state = new ActorInfo("drpplant2", new BotFragileInfo(), new BuildingInfo(), Buildable("Null"));
			Assert.That(BotFragileRule.IsFragile(state), Is.False);
		}

		[Test]
		public void BuildingWithTheMarkerAndAPlayerQueueIsFragile()
		{
			var palace = new ActorInfo("dunepalace", new BotFragileInfo(), new BuildingInfo(), Buildable("Building"));
			Assert.That(BotFragileRule.IsFragile(palace), Is.True);
		}

		[Test]
		public void BuildingWithoutTheMarkerIsNotFragile()
		{
			var depot = new ActorInfo("depot", new BuildingInfo(), Buildable("Building"));
			Assert.That(BotFragileRule.IsFragile(depot), Is.False);
		}
	}
}
