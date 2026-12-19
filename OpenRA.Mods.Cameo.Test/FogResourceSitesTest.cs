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
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// BWM step 5 slice 8b (row fog_resource_sites, capability; needs fog_resource_view): the base builder's resource layer is a wrapper that answers from the team's ore view. Pinned on source.
	[TestFixture]
	public sealed class FogResourceSitesTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");
		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		[Test]
		public void TheRowIsOffInCodeLatchedAtCreationAndWrapsTheBaseBuildersLayerFieldOnce()
		{
			var bb = Source("mods/CA/Traits/BotModules/BaseBuilderBotModuleCA.cs");
			Assert.That(bb, Does.Contain("public readonly bool FogResourceSites = false;"));
			Assert.That(bb, Does.Contain("bool FogResourceSitesOn => Info.FogResourceSites && switchesActive && !ablateFogResourceSites.Off(player, AblationIds.FogResourceSites);"));
			Assert.That(bb, Does.Contain("_ = ablateFogResourceSites.Off(player, AblationIds.FogResourceSites); // LATCH-LOAD-01"));
			Assert.That(bb, Does.Contain("resourceLayer = new FogResourceLayer(resourceLayer, player, () => FogResourceSitesOn);"));
			Assert.That(bb.Split("new FogResourceLayer(").Length - 1, Is.EqualTo(1), "one wrapper, at the one field the queue managers, the site search and the static helpers receive");
			Assert.That(Source("mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.FogResourceSites.cs"), Does.Contain("FogResourceSites = \"fog_resource_sites\""));

			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml.Split("FogResourceSites: true").Length - 1, Is.EqualTo(1), "armed in the genericbot base builder block only");
			var block = yaml.Substring(0, yaml.IndexOf("FogResourceSites: true", StringComparison.Ordinal));
			Assert.That(block.Substring(block.LastIndexOf("\n\tB", StringComparison.Ordinal), 40), Does.StartWith("\n\tBaseBuilderBotModuleCA@generic"));

			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  fog_resource_sites: [fog_resource_view]"));
			Assert.That(switches, Does.Contain("\n  fog_resource_sites: capability"));
			Assert.That(switches, Does.Contain("\n  fog_resource_sites:                #"));
		}

		[Test]
		public void TheWrapperAnswersFromTheSeamOnlyWhileArmedAndDelegatesEverythingElseToTheLiveLayer()
		{
			var src = Source("mods/CA/Traits/BotModules/BotModuleLogic/FogResourceLayer.cs");
			Assert.That(src, Does.Contain("if (armed())"));
			Assert.That(src, Does.Contain("seam.TryResourceTypeNow(cell, out var type, out var amount)"));
			Assert.That(src, Does.Contain("return live.GetResource(cell);"), "the live answer is the fallback, whatever declines");
			foreach (var member in new[] { "live.GetMaxDensity(", "live.CanAddResource(", "live.AddResource(", "live.RemoveResource(", "live.ClearResources(", "live.IsVisible(", "live.IsEmpty", "live.Info", "live.CellChanged += value", "live.CellChanged -= value" })
				Assert.That(src, Does.Contain(member));
		}

		[Test]
		public void TheNowReadTestsVisibilityBeforeItReadsTheLiveValue()
		{
			var src = Source("mods/Cameo/Traits/BotModules/TeamResourceView.cs");
			var now = src.Substring(src.IndexOf("public bool TryNow(", StringComparison.Ordinal));
			now = now.Substring(0, now.IndexOf("public bool TryAt(", StringComparison.Ordinal) > 0 ? now.IndexOf("/// <summary>True while the view serves", StringComparison.Ordinal) : now.Length);
			Assert.That(now.IndexOf("if (SeenNow(cell))", StringComparison.Ordinal), Is.GreaterThan(0).And.LessThan(now.IndexOf("layer.GetResource(cell)", StringComparison.Ordinal)));
			Assert.That(now, Does.Contain("board.TryAt(cell, tick, out type, out amount, out _);"), "an unseen cell is answered from the remembered record");
			Assert.That(Source("mods/Cameo/Traits/BotModules/BotSituation.cs"), Does.Contain("return FogResourceViewOn && teamResource.TryNow(cell, player.World.WorldTick, out type, out amount);"));
		}
	}
}
