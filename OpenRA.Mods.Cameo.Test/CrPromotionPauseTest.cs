#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// CR-011: every category the genericbot lists in UpgradeServiceThroughPause needs a code handler; Promotions has its own row (pb_promotion_through_pause).
	[TestFixture]
	public sealed class CrPromotionPauseTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static System.Collections.Immutable.ImmutableArray<MiniYamlNode> Player() => MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes;

		[Test]
		public void PromotionsHasItsOwnRowAndSwitchCase()
		{
			Assert.That(AblationIds.ProdBusyPromotionThroughPause, Is.EqualTo("pb_promotion_through_pause"));
			var src = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(src, Does.Contain("\"Promotions\" => !ablateThroughPausePromotion.Off(player, AblationIds.ProdBusyPromotionThroughPause),"));
			Assert.That(src, Does.Contain("ablateThroughPauseAddon, ablateThroughPausePromotion;"));
		}

		[Test]
		public void EveryCategoryTheGenericbotListsHasACodeHandler()
		{
			var list = Player().Single(n => n.Key == "UnitBuilderBotModuleCA@generic").Value.Nodes
				.Single(n => n.Key == "UpgradeServiceThroughPause").Value.Value
				.Split(',', StringSplitOptions.TrimEntries);
			var src = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(list, Is.Not.Empty);
			foreach (var category in list)
				Assert.That(src, Does.Contain($"\"{category}\" => !ablateThroughPause"), category);
		}
	}
}
