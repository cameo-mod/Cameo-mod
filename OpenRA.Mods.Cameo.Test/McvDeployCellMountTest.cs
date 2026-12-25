using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class McvDeployCellMountTest
	{
		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
			"tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		[Test]
		public void OriginalInstanceIsByteIdenticalExceptForAddedSearchCondition()
		{
			var original = Fixture("mcv_deploy_cell_legacy_block_02.yaml");
			var expected = original.Replace("\tMcvExpansionManagerBotModule:\n",
				"\tMcvExpansionManagerBotModule:\n\t\tSkipUnreachableDeployCellsCondition: genericbot\n")
				// MCV-FACTORY-TKM-01: the TKM MCV is built at the war factory. The list named the yard, so a TKM bot with no yard never asked for an MCV.
				.Replace("futuretech_warpgate, tkm_constructionyard, ", "futuretech_warpgate, tkm_warfactory, ")
				// SCRIN_BOT_BASICS_01 and ARMYMEN_BOT_BASICS_01 (run E): the Scrin and Army Men MCVs, and the two Scrin buildings that build the Scrin MCV.
				.Replace("plymouth_convec_structure_factory\n", "plymouth_convec_structure_factory, scrin_drone_ship, army_dozer\n")
				.Replace("plymouth_factory_vehicle\n", "plymouth_factory_vehicle, scrin_gravity_stabilizer, scrin_warp_chasm\n");
			Assert.That(expected, Does.Contain("futuretech_warpgate, tkm_warfactory, "));
			Assert.That(Fixture("mcv_deploy_ai.yaml"), Does.Contain(expected));
		}

		[Test]
		public void RealYamlArmsOnlyGenericAndRetainsClassicDefaults()
		{
			var nodes = MiniYaml.FromString(Fixture("mcv_deploy_ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes;
			Assert.That(nodes.Count(n => n.Key.Split('@')[0] == "McvExpansionManagerBotModule"), Is.EqualTo(1));
			var info = FieldLoader.Load<McvExpansionManagerBotModuleInfo>(nodes.Single(n => n.Key == "McvExpansionManagerBotModule").Value);
			Assert.That(info.RequiresCondition.Evaluate(new Dictionary<string, int> { ["classicbot"] = 1 }), Is.True);
			Assert.That(info.RequiresCondition.Evaluate(new Dictionary<string, int> { ["genericbot"] = 1 }), Is.True);
			Assert.That(info.SkipUnreachableDeployCellsCondition.Evaluate(new Dictionary<string, int> { ["classicbot"] = 1 }), Is.False);
			Assert.That(info.SkipUnreachableDeployCellsCondition.Evaluate(new Dictionary<string, int> { ["genericbot"] = 1 }), Is.True);
		}
	}
}
