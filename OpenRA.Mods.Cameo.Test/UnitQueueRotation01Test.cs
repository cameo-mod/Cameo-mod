#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;

namespace OpenRA.Mods.Cameo.Test
{
	// UNIT-QUEUE-ROTATION-01: the first turn of a unit pass goes to each queue the bot has, equally often; names without a queue take none.
	[TestFixture]
	public class UnitQueueRotation01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static readonly string[] Names =
		[
			"Infantry", "RAInfantry", "SCZergInfantry", "Vehicle", "RAVehicle", "Starport", "Aircraft", "RAAircraft", "Naval", "RANaval",
			"Addons", "Upgrades", "Research", "Promotions",
		];

		static readonly string[] Four = ["Infantry", "Vehicle", "Aircraft", "Naval"];

		// The queues served first, pass by pass, for a list of names and the queues the player has at each pass.
		static List<string> Firsts(string[] names, int passes, Func<int, string[]> owned)
		{
			var firsts = new List<string>();
			var last = -1;
			for (var pass = 0; pass < passes; pass++)
			{
				var have = owned(pass);
				var next = ProdBusyCA.NextTurn(last, names.Length, i => have.Contains(names[i]));
				if (next < 0)
					continue;

				last = next;
				firsts.Add(names[next]);
			}

			return firsts;
		}

		[Test]
		public void FourRealQueuesGetEqualFirstTurns()
		{
			var firsts = Firsts(Names, 40, _ => Four);
			foreach (var name in Four)
				Assert.That(firsts.Count(f => f == name), Is.EqualTo(10), name);
		}

		[Test]
		public void FiveNamesWithoutAQueueChangeNothing()
		{
			string[] more = [.. Names, "ScrinInfantry", "ScrinVehicle", "ScrinAdvancedVehicle", "ScrinAircraft", "ScrinWarpAircraft"];
			Assert.That(Firsts(more, 40, _ => Four), Is.EqualTo(Firsts(Names, 40, _ => Four)));
		}

		[Test]
		public void ALostFactoryLeavesTheTurnsAndARebuiltOneReturns()
		{
			// The vehicle factory is lost right after its own first turn (pass 2) and stands again from pass 7.
			var without = new[] { "Infantry", "Aircraft", "Naval" };
			var firsts = Firsts(Names, 11, pass => pass >= 2 && pass < 7 ? without : Four);
			Assert.That(firsts, Is.EqualTo(new[]
			{
				"Infantry", "Vehicle", "Aircraft", "Naval", "Infantry", "Aircraft", "Naval", "Infantry", "Vehicle", "Aircraft", "Naval",
			}));
		}

		[Test]
		public void NoQueueGivesNoTurn()
		{
			Assert.That(ProdBusyCA.NextTurn(-1, Names.Length, _ => false), Is.EqualTo(-1));
			Assert.That(ProdBusyCA.NextTurn(3, 0, _ => true), Is.EqualTo(-1));
		}

		[Test]
		public void TheRowIsSwitchGatedArmedOnTheGenericInstanceOnlyAndSkipsUpgradeServiceQueues()
		{
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("pb_rotate_live_queues"));

			var unit = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(unit, Does.Contain("public readonly bool RotateLiveQueues = false;"));
			Assert.That(unit, Does.Contain("bool RotateLiveOn => switchesActive && Info.RotateLiveQueues && !ablateRotateLive.Off(player, AblationIds.ProdFixRotateLiveQueues);"));
			Assert.That(unit, Does.Contain("var first = RotateLiveOn ? ProdBusyCA.NextTurn(liveTurnIndex, Info.UnitQueues.Length, HoldsFirstTurn) : -1;"));
			Assert.That(unit, Does.Contain("if (UpgradeServiceOn && Array.IndexOf(Info.UpgradeServiceQueues, category) >= 0)\n\t\t\t\treturn false;"));
			Assert.That(unit, Does.Contain("return AIUtils.FindQueues(player, category).Any();"), "the shared queue index, no world walk");

			var blocks = MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes;
			var armed = blocks.Where(b => b.Value.Nodes.Any(n => n.Key == "RotateLiveQueues")).Select(b => b.Key).ToArray();
			Assert.That(armed, Is.EqualTo(new[] { "UnitBuilderBotModuleCA@generic" }));
		}
	}
}
