#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class DefencePrereqFirst01Test
	{
		static DefencePrereqCA.Node Node(string name, int cost, string[] needs, params string[] gives) =>
			new(name, cost, needs, gives, []);

		[Test]
		public void BlockedDefenceCannotEndPriorityAndAnotherProducerMayStillBuildIt()
		{
			var dir = Path.Combine(TestContext.CurrentContext.TestDirectory, "source/mods/CA/Traits/BotModules/BotModuleLogic");
			var rank = File.ReadAllText(Path.Combine(dir, "DefencePrereqCA.cs")).Replace("\r", "");
			var check = rank.IndexOf("eligible = !NavalNeedsWater(actor) && !NoSpaceBanned(actor.Name);", System.StringComparison.Ordinal);
			var skip = rank.IndexOf("if (!eligible)\n\t\t\t\t\t\tcontinue;", System.StringComparison.Ordinal);
			var ready = rank.IndexOf("if (producer.CanBuild(actor))\n\t\t\t\t\t\treturn;", System.StringComparison.Ordinal);
			var describe = rank.IndexOf("if (first && Describe(actor, 0, [])", System.StringComparison.Ordinal);
			Assert.That(rank, Does.Contain("var first = !sites.TryGetValue(actor, out var eligible);"));
			Assert.That(check, Is.GreaterThanOrEqualTo(0));
			Assert.That(skip, Is.GreaterThan(check));
			Assert.That(ready, Is.GreaterThan(skip));
			Assert.That(describe, Is.GreaterThan(ready));
			var tech = File.ReadAllText(Path.Combine(dir, "BaseBuilderQueueManagerCA.TechBuild01.cs")).Replace("\r", "");
			Assert.That(tech, Does.Contain("techOffers.Sort();\n\t\t\t\tRankDefenceProvider(queue, s, buildable);\n\t\t\t\ts.TechOffers = techOffers;"));
		}

		[Test]
		public void FirstCannonUsesForgeBeforeOrdinaryTech()
		{
			var offers = new List<TechOffer> { new("core", -1, false), new("forge", -1, false) };
			var map = new Dictionary<string, List<DefencePrereqCA.Node>> { ["forge"] = [Node("forge", 1500, [], "forge")] };
			var targets = new List<DefencePrereqCA.Node> { Node("cannon", 0, ["forge"]) };
			var choice = DefencePrereqCA.Cheapest(offers, targets, map);
			Assert.That(choice, Is.EqualTo(new DefencePrereqCA.Choice("forge", "cannon", 1500)));
			DefencePrereqCA.Promote(offers, choice);
			Assert.That(offers[0].Name, Is.EqualTo("forge"));
			Assert.That(offers[1].Name, Is.EqualTo("core"));

			offers[0] = new TechOffer("forge", 40, false);
			offers.Sort();
			Assert.That(DefencePrereqCA.Cheapest(offers, targets, map).Provider, Is.Null);
			Assert.That(offers[0].Name, Is.EqualTo("core"));
			targets.Add(Node("already", 0, []));
			offers[1] = new TechOffer("forge", -1, false);
			Assert.That(DefencePrereqCA.Cheapest(offers, targets, map).Provider, Is.Null);
		}

		[Test]
		public void CountSharedCostOnceAndRejectCircularAndUnreachableChains()
		{
			var shared = Node("factory", 300, [], "left", "right");
			var providers = new Dictionary<string, List<DefencePrereqCA.Node>>
			{
				["left"] = [shared],
				["right"] = [shared],
				["last"] = [Node("tower", 200, ["left", "right"], "last")],
				["direct"] = [Node("lab", 600, [], "direct")],
				["loop"] = [Node("cycle", 1, ["loop"], "loop")]
			};
			var targets = new List<DefencePrereqCA.Node>
			{
				Node("a", 0, ["last"]), Node("b", 0, ["direct"]),
				Node("c", 0, ["left", "loop"]), Node("d", 0, ["left", "missing"])
			};
			var offers = new List<TechOffer> { new("lab", -1, false), new("factory", -1, false) };
			Assert.That(DefencePrereqCA.Cheapest(offers, targets, providers), Is.EqualTo(new DefencePrereqCA.Choice("factory", "a", 500)));
			providers["direct"] = [Node("lab", 400, [], "direct")];
			Assert.That(DefencePrereqCA.Cheapest(offers, targets, providers).Provider, Is.EqualTo("lab"));
		}

		[Test]
		public void OnlyAfterOpeningAndRefineryBeforeAnyArmedCopy()
		{
			Assert.That(DefencePrereqCA.Eligible(true, false, false, false, 0), Is.True);
			Assert.That(DefencePrereqCA.Eligible(false, false, false, false, 0), Is.False);
			Assert.That(DefencePrereqCA.Eligible(true, true, false, false, 0), Is.False);
			Assert.That(DefencePrereqCA.Eligible(true, false, true, false, 0), Is.False);
			Assert.That(DefencePrereqCA.Eligible(true, false, false, true, 0), Is.False);
			Assert.That(DefencePrereqCA.Eligible(true, false, false, false, 1), Is.False);
		}
	}
}
