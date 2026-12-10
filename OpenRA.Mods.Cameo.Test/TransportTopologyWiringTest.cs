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

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Fransbot.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT-WORLD-MODEL-01 step 3 (S3a, design 04 sections 4.3 to 4.5): the transport commander reads the narrow topology contract, the Frans map always wins over the
	// shared world topology (fransbot is unchanged), both switches are off in code and armed in the yaml, and the landing-craft pool cap of a shared-topology bot is
	// the learned knob. Source-text pins (no World fixture exists for these modules), plus the pure cap rule.
	[TestFixture]
	public sealed class TransportTopologyWiringTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string what) => text.Split(new[] { what }, StringSplitOptions.None).Length - 1;

		// Code only: whole-line // comments and trailing // comments are dropped (the module explains itself in comments that name the pinned members).
		static string Code(string text) => string.Join("\n", text.Split('\n').Select(line =>
		{
			var i = line.IndexOf("//", StringComparison.Ordinal);
			return i >= 0 ? line[..i] : line;
		}));

		static string Frans() => Code(Source("mods/Fransbot/Traits/FransTransportCommanderBotModule.cs"));

		static string Section(string text, string from, string to)
		{
			var a = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), from);
			var b = text.IndexOf(to, a + from.Length, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), to);
			return text.Substring(a, b - a);
		}

		// One trait block of a tab-indented yaml file: the header line and its two-tab lines.
		static string Block(string yaml, string trait)
		{
			var m = Regex.Match(yaml, "(?<=\n)\t" + Regex.Escape(trait) + ":\n(?:\t\t[^\n]*\n)*");
			Assert.That(m.Success, Is.True, "no block " + trait);
			return m.Value;
		}

		static string Resolve(string code) => Section(code, "IBotTransportTopology ResolveTransportTopology()", "\n\t\t}\n");

		sealed class Knobs : IBotLearnedKnobs
		{
			readonly int? permille;
			public Knobs(int? permille) { this.permille = permille; }

			public bool TryResolvePermille(string knob, out int value)
			{
				value = permille ?? 0;
				return permille.HasValue && knob == FransTransportCommanderBotModule.LandingCraftPoolKnob;
			}
		}

		[Test]
		public void ThePlannersReadOnlyTheNarrowContract()
		{
			var code = Frans();

			// The Frans service field is left in five places: its declaration, its Live assignment, and the three reads inside ResolveTransportTopology.
			Assert.That(Count(code, "strategicMapService"), Is.EqualTo(5));
			Assert.That(Count(code, "IFransStrategicMapService strategicMapService;"), Is.EqualTo(1));
			Assert.That(Count(code, "strategicMapService = Live(mountedStrategicMapService);"), Is.EqualTo(1));
			Assert.That(Count(Resolve(code), "strategicMapService"), Is.EqualTo(3), "every other read is inside the resolution");

			Assert.That(code, Does.Contain("transportTopology = ResolveTransportTopology();"));
			Assert.That(Count(code, "transportTopology."), Is.GreaterThan(0), "the planners read the contract");
			foreach (var old in new[] { ".GetGroundShoreAccess(", ".AmphibiousHandoffs", ".IsAmphibiousHandoff(" })
				Assert.That(code, Does.Not.Contain(old), "a Frans map member is read directly: " + old);

			var near = Section(code, "IEnumerable<CPos> AmphibiousHandoffCellsNear(CPos cell, int radius)", "\n\t\t}\n");
			Assert.That(near, Does.Contain("var topology = transportTopology;"));
			Assert.That(near, Does.Contain("if (radius <= 0 || topology == null)\n\t\t\t\treturn Enumerable.Empty<CPos>();"));
			Assert.That(near, Does.Contain("return topology.HandoffNavalCellsNear(cell, radius);"));
		}

		[Test]
		public void TheFransMapWinsBeforeTheSwitchIsRead()
		{
			var code = Frans();
			var resolve = Resolve(code);
			var fransTest = resolve.IndexOf("if (strategicMapService != null)", StringComparison.Ordinal);
			var fransReturn = resolve.IndexOf("return fransTopologyAdapter;", StringComparison.Ordinal);
			var switchTest = resolve.IndexOf("Info.UseSharedTransportTopology", StringComparison.Ordinal);
			Assert.That(fransTest, Is.GreaterThanOrEqualTo(0));
			Assert.That(fransReturn, Is.GreaterThan(fransTest), "the adapter is returned inside the Frans test");
			Assert.That(switchTest, Is.GreaterThan(fransReturn), "the switch is read only after the Frans map was found absent");
			Assert.That(resolve, Does.Contain("fransTopologyAdapter = new FransTransportTopologyAdapter(world, strategicMapService);"));
			Assert.That(resolve, Does.Contain("return Info.UseSharedTransportTopology && sharedTransportTopology != null && sharedTransportTopology.Ready ? sharedTransportTopology : null;"));

			// The switch has one declaration and one read, and that read is the one above.
			Assert.That(Count(code, "UseSharedTransportTopology"), Is.EqualTo(2));
			Assert.That(Count(code, "sharedTransportTopology = self.World.WorldActor.TraitsImplementing<IBotTransportTopology>().FirstOrDefault();"), Is.EqualTo(1));
		}

		[Test]
		public void TheFransAdapterKeepsTheOldHandoffWalk()
		{
			var adapter = Code(Source("mods/Fransbot/Traits/FransTransportTopologyAdapter.cs"));
			var near = Section(adapter, "public IEnumerable<CPos> HandoffNavalCellsNear(CPos cell, int radius)", "\n\t\t}\n");
			Assert.That(near, Does.Contain("FindTilesInAnnulus(cell, 1, radius)"));
			Assert.That(near, Does.Contain("map.AmphibiousHandoffs"));
			Assert.That(near, Does.Contain(".Select(handoff => handoff.NavalCell)"));
			Assert.That(near, Does.Contain(".Distinct()"));
			Assert.That(near, Does.Contain(".Where(nearby.Contains)"));
			Assert.That(near.IndexOf(".Distinct()", StringComparison.Ordinal), Is.LessThan(near.IndexOf(".Where(nearby.Contains)", StringComparison.Ordinal)), "Distinct, then the filter, as before");

			// The other members forward one to one.
			Assert.That(adapter, Does.Contain("public bool TryGetGroundLandmassId(CPos cell, out int landmassId) => map.TryGetGroundLandmassId(cell, out landmassId);"));
			Assert.That(adapter, Does.Contain("public bool TryGetNavalRegionId(CPos cell, out int navalRegionId) => map.TryGetNavalRegionId(cell, out navalRegionId);"));
			Assert.That(adapter, Does.Contain("public bool IsShorePair(CPos groundCell, CPos navalCell) => map.IsAmphibiousHandoff(groundCell, navalCell);"));
			Assert.That(adapter, Does.Contain("return all ??= Convert(map.AmphibiousHandoffs);"));
			Assert.That(adapter, Does.Contain("byLandmass[groundLandmassId] = access = Convert(map.GetGroundShoreAccess(groundLandmassId));"));
			Assert.That(adapter, Does.Contain("public int Generation => map.TerrainKnowledgeVersion;"));
		}

		[Test]
		public void BothSwitchesAreOffInCodeAndArmedInTheYaml()
		{
			Assert.That(Frans(), Does.Contain("public readonly bool UseSharedTransportTopology = false;"));

			var trait = Source("mods/Cameo/Traits/World/BotTransportTopology.cs");
			Assert.That(trait, Does.Contain("public readonly bool TransportTopology01 = false;"));
			Assert.That(trait, Does.Contain("if (!info.TransportTopology01 || !w.Players.Any(p => p.IsBot))\n\t\t\t\treturn;"), "nothing is built with the switch off or without a bot");
			Assert.That(trait, Does.Contain("public bool Ready => core != null;"));

			var ai = Source("packaging/ai.yaml");
			Assert.That(Count(ai, "\tBotTransportTopology:"), Is.EqualTo(1), "one topology per world");
			var world = ai.IndexOf("\nWorld:\n", StringComparison.Ordinal);
			var mounted = ai.IndexOf("\n\tBotTransportTopology:\n", StringComparison.Ordinal);
			Assert.That(world, Is.GreaterThanOrEqualTo(0), "no World section");
			Assert.That(mounted, Is.GreaterThan(world));
			Assert.That(ai[(world + "\nWorld:".Length)..mounted], Does.Not.Match("\n[^\t\n]"), "the mount is in the World section: no other top-level key comes before it");
			Assert.That(Block(ai, "BotTransportTopology"), Does.Contain("\t\tTransportTopology01: true\n"));

			var mount = Block(Source("packaging/fransbot.yaml"), "FransTransportCommanderBotModule");
			Assert.That(mount, Does.Contain("\t\tUseSharedTransportTopology: true\n"));
			Assert.That(mount, Does.Contain("\t\tRequiresCondition: enable-fransbot || engt-transport\n"), "the mount the tier bots run");
		}

		[Test]
		public void TheProbeActorsEqualTheFransStrategicMapProbes()
		{
			var shared = Block(Source("packaging/ai.yaml"), "BotTransportTopology");
			var frans = Block(Source("packaging/fransbot.yaml"), "FransStrategicMapBotModule");
			foreach (var field in new[] { "GroundProbeActorType", "NavalProbeActorType" })
			{
				var a = Regex.Match(shared, "\t\t" + field + ": (?<type>[^\n]+)\n");
				var b = Regex.Match(frans, "\t\t" + field + ": (?<type>[^\n]+)\n");
				Assert.That(a.Success, Is.True, field + " is not set on BotTransportTopology");
				Assert.That(b.Success, Is.True, field + " is not set on FransStrategicMapBotModule");
				Assert.That(a.Groups["type"].Value.Trim(), Is.EqualTo(b.Groups["type"].Value.Trim()), field + ": both maps must derive passability from the same actor");
			}
		}

		[Test]
		public void TheLandingCraftCapIsReadThroughOneHelper()
		{
			var code = Frans();

			// The Info value is read once, inside the helper, and only when the bot does not plan on the shared topology.
			Assert.That(Count(code, "Info.MaximumLandingCraftPool"), Is.EqualTo(1));
			var helper = Section(code, "int LandingCraftPoolCap()", "\n\t\t}\n");
			Assert.That(helper, Does.Contain("if (!ReadsSharedTransportTopology)\n\t\t\t\treturn Info.MaximumLandingCraftPool;"));
			Assert.That(helper, Does.Contain("return SharedLandingCraftPoolCap(learnedKnobs);"));
			Assert.That(code, Does.Contain("bool ReadsSharedTransportTopology => transportTopology != null && transportTopology is not FransTransportTopologyAdapter;"));

			// The cap sites: the two service members every landing-craft reader goes through, and the two log lines.
			Assert.That(code, Does.Contain("int IFransCaptureTransportService.MaximumLandingCraftPool => LandingCraftPoolCap();"));
			Assert.That(code, Does.Contain("int IFransCaptureTransportService.MaximumNonStrategicLandingCraftPool => NonStrategicLandingCraftPoolCap();"));
			Assert.That(code, Does.Contain("var nonStrategicCap = landingCraftService.MaximumNonStrategicLandingCraftPool;\n\t\t\t\t\tif (totalLandingCraft >= nonStrategicCap)"));
			Assert.That(Count(code, "LandingCraftPoolCap()"), Is.EqualTo(7), "two helpers, their two service members, the inner call and the two log lines");

			// With the Frans map live the non-strategic cap is the old expression on the old value.
			var nonStrategic = Section(code, "int NonStrategicLandingCraftPoolCap()", "\n\t\t}\n");
			Assert.That(nonStrategic, Does.Contain("if (ReadsSharedTransportTopology && amphibiousExpansionService == null)\n\t\t\t\treturn cap;"));
			Assert.That(nonStrategic, Does.Contain("return Math.Max(0, cap - 1);"));

			Assert.That(code, Does.Contain("learnedKnobs = self.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();"));
		}

		[Test]
		public void TheSharedCapStartsAtOneAndStaysInsideItsBounds()
		{
			Assert.That(FransTransportCommanderBotModule.LandingCraftPoolKnob, Is.EqualTo("transport.landing_craft_pool"));
			Assert.That(FransTransportCommanderBotModule.SharedLandingCraftPoolStart, Is.EqualTo(1));
			Assert.That(FransTransportCommanderBotModule.SharedLandingCraftPoolMin, Is.EqualTo(0));
			Assert.That(FransTransportCommanderBotModule.SharedLandingCraftPoolMax, Is.EqualTo(3));

			Assert.That(FransTransportCommanderBotModule.SharedLandingCraftPoolCap(null), Is.EqualTo(1), "no knob provider");
			Assert.That(FransTransportCommanderBotModule.SharedLandingCraftPoolCap(new Knobs(null)), Is.EqualTo(1), "the snapshot does not hold the knob");
			Assert.That(FransTransportCommanderBotModule.SharedLandingCraftPoolCap(new Knobs(1000)), Is.EqualTo(1), "neutral");
			Assert.That(FransTransportCommanderBotModule.SharedLandingCraftPoolCap(new Knobs(2000)), Is.EqualTo(2));
			Assert.That(FransTransportCommanderBotModule.SharedLandingCraftPoolCap(new Knobs(3000)), Is.EqualTo(3));
			Assert.That(FransTransportCommanderBotModule.SharedLandingCraftPoolCap(new Knobs(9000)), Is.EqualTo(3), "upper bound");
			Assert.That(FransTransportCommanderBotModule.SharedLandingCraftPoolCap(new Knobs(400)), Is.EqualTo(0), "0 = no landing craft");
			Assert.That(FransTransportCommanderBotModule.SharedLandingCraftPoolCap(new Knobs(-5)), Is.EqualTo(0), "lower bound");
		}

		[Test]
		public void TheKnobIsRegisteredFrozenWithStartOneAndBoundsZeroToThree()
		{
			var match = Regex.Match(Source("packaging/learnables.yaml"), @"\n    transport\.landing_craft_pool:\n((?:        [^\n]*\n)+)");
			Assert.That(match.Success, Is.True, "the registry row is missing");
			var row = match.Groups[1].Value;
			Assert.That(row, Does.Contain("        bounds: min=0,max=3,safety_floor=0,unit=landing_craft\n"));
			Assert.That(row, Does.Contain("        prior: 1\n"));
			Assert.That(row, Does.Contain("        state: frozen_until_training_gate\n"), "read-only until the training gate");
			Assert.That(row, Does.Contain("        method: learn_all_v1_four_value_geometric_mean\n"));
			Assert.That(row, Does.Contain("        owner: OpenRA.Mods.Fransbot/Traits/FransTransportCommanderBotModule.cs:FransTransportCommanderBotModule\n"));
		}

		[Test]
		public void TheSwitchIsRegisteredWithBothFields()
		{
			var switches = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "increment_switches.yaml")).Replace("\r\n", "\n");
			Assert.That(switches, Does.Contain("\n  transport_topology: capability"));
			var group = Regex.Match(switches, @"\n  transport_topology:[^\n]*\n((?:    [^\n]*\n)+)");
			Assert.That(group.Success, Is.True, "the group is missing");
			Assert.That(group.Groups[1].Value, Is.EqualTo("    BotTransportTopology:\n      TransportTopology01: true\n    FransTransportCommanderBotModule:\n      UseSharedTransportTopology: true\n"));
		}
	}
}
