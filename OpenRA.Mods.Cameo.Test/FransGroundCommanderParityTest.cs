#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Frozen;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// FRANS-PRUNE-01 (Opus ruling, option 1): the disabled dormant Ground Commander answered two live queries, so the prune keeps those answers on the
	/// LIVE side. These pins check the moved rule and the moved forward-objective chain against the eb0772f40 behaviour, for the representative type
	/// set and the anchor-present and anchor-absent cases. The expected values are read off the eb0772f40 code (IsManagedGroundCombatActorType and
	/// TryGetForwardObjective) and its ground1 lists, which were the first Ground Commander instance (the one FirstOrDefault returned).
	/// </summary>
	[TestFixture]
	public class FransGroundCommanderParityTest
	{
		const string Frans = "OpenRA.Mods.Fransbot/Traits/";

		// Membership taken from the eb0772f40 ground1 lists: a10 / ra2_allies_harrier (air), ra1_allies_gunboat (naval), td_gdi_tiberiumharvester (excluded).
		static readonly FrozenSet<string> Air = new[] { "ra2_allies_harrier" }.ToFrozenSet();
		static readonly FrozenSet<string> Naval = new[] { "ra1_allies_gunboat" }.ToFrozenSet();
		static readonly FrozenSet<string> Excluded = new[] { "td_gdi_tiberiumharvester" }.ToFrozenSet();

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + System.AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		static bool Managed(bool attack, bool mobile, bool aircraft, string type) =>
			FransGeneralBotModule.ClassifyManagedGround(attack, mobile, aircraft, type, Excluded, Air, Naval);

		[Test]
		public void TheGroundClassificationMatchesTheEb0772f40Rule()
		{
			// Managed ground: attack-capable, mobile, not aircraft, not in any list.
			Assert.That(Managed(true, true, false, "td_gdi_battletank"), Is.True, "managed ground unit counts as ground combat");

			// Aircraft: the AircraftInfo trait excludes it, even with attack and mobility.
			Assert.That(Managed(true, true, true, "td_gdi_orca"), Is.False, "aircraft never counts as ground");

			// Air list, naval list and excluded list each exclude an otherwise managed type.
			Assert.That(Managed(true, true, false, "ra2_allies_harrier"), Is.False, "AirTypes exclusion");
			Assert.That(Managed(true, true, false, "ra1_allies_gunboat"), Is.False, "NavalTypes exclusion");
			Assert.That(Managed(true, true, false, "td_gdi_tiberiumharvester"), Is.False, "ExcludedGroundTypes exclusion");

			// No attack base, not mobile (a building-like actor), and the empty type: all false.
			Assert.That(Managed(false, true, false, "td_gdi_mobileconstructionvehicle"), Is.False, "a truck without AttackBase is not a combat unit");
			Assert.That(Managed(true, false, false, "td_gdi_humvee"), Is.False, "not mobile");
			Assert.That(Managed(true, true, false, ""), Is.False, "empty actor type");
		}

		[Test]
		public void TheForwardObjectiveChainMatchesTheEb0772f40Order()
		{
			var anchor = new CPos(10, 20);
			var priority = new CPos(30, 40);

			// Anchor present: the anchor wins, whatever the priority sector says.
			Assert.That(FransGeneralBotModule.ChooseForwardObjective(anchor, null, priority, out var chosen), Is.True);
			Assert.That(chosen, Is.EqualTo(anchor));

			// Anchor absent: the disabled BaseBuilder's strategic front is null, so the first priority sector answers.
			Assert.That(FransGeneralBotModule.ChooseForwardObjective(null, null, priority, out chosen), Is.True);
			Assert.That(chosen, Is.EqualTo(priority));

			// Anchor absent and no priority sector: no objective.
			Assert.That(FransGeneralBotModule.ChooseForwardObjective(null, null, null, out chosen), Is.False);
		}

		[Test]
		public void TheGroundListsStayOnTheLiveGeneralSection()
		{
			// The ground lists moved from the removed Ground Commander block onto the live General section. The generator emits fields sorted,
			// so the check scans the whole General block (its 2-tab field lines) rather than pinning positions.
			var yaml = RepoFile("mods/cameo/ai/fransbot_lists.yaml");
			var lines = yaml.Split('\n');
			var header = System.Array.FindIndex(lines, l => l == "\tFransGeneralBotModule:");
			Assert.That(header, Is.GreaterThanOrEqualTo(0), "General section header present");
			var section = lines.Skip(header + 1).TakeWhile(l => l.StartsWith("\t\t", System.StringComparison.Ordinal)).ToList();
			Assert.That(section.Any(l => l.StartsWith("\t\tAirTypes: ", System.StringComparison.Ordinal) && l.Contains("ra2_allies_harrier")), Is.True, "AirTypes on General");
			Assert.That(section.Any(l => l.StartsWith("\t\tExcludedGroundTypes: ", System.StringComparison.Ordinal) && l.Contains("td_gdi_tiberiumharvester")), Is.True, "ExcludedGroundTypes on General");
			Assert.That(section.Any(l => l.StartsWith("\t\tNavalTypes: ", System.StringComparison.Ordinal) && l.Contains("ra1_allies_gunboat")), Is.True, "NavalTypes on General");
		}

		[Test]
		public void EveryLiveReaderKeyIsEmitted()
		{
			// FRANS-PRUNE-01 behaviour-neutral proof: every yaml-backed field a live Fransbot Info class declares (FrozenSet, FrozenDictionary or
			// ImmutableArray) must be a key of its own module section in the generated file. FransActorClass is a runtime record, not a trait Info, so it is skipped.
			var root = RepoRoot();
			var emitted = ParseSections(File.ReadAllText(Path.Combine(root, "mods/cameo/ai/fransbot_lists.yaml")).Replace("\r\n", "\n"));
			var infoClass = new System.Text.RegularExpressions.Regex(@"class (Frans\w+BotModule)Info\b");
			var reader = new System.Text.RegularExpressions.Regex(@"public readonly (?:FrozenSet<[^=;]*>|FrozenDictionary<[^=;]*>|ImmutableArray<[^=;]*>) (\w+)\s*[=;]");
			var checkedKeys = 0;

			foreach (var file in Directory.GetFiles(Path.Combine(root, Frans), "*.cs"))
			{
				if (Path.GetFileName(file) == "FransActorClass.cs")
					continue;

				var text = File.ReadAllText(file);
				var cls = infoClass.Match(text);
				if (!cls.Success)
					continue;

				// The Info block runs from its class line to the next top-level class in the same file.
				var end = text.IndexOf("\n\tpublic class ", cls.Index + 1, System.StringComparison.Ordinal);
				var block = text.Substring(cls.Index, end < 0 ? text.Length - cls.Index : end - cls.Index);
				var module = cls.Groups[1].Value;

				foreach (System.Text.RegularExpressions.Match m in reader.Matches(block))
				{
					var key = m.Groups[1].Value;
					checkedKeys++;
					Assert.That(emitted.TryGetValue(module, out var keys) && keys.Contains(key), Is.True,
						module + "." + key + " is read by a live reader and must be emitted in fransbot_lists.yaml");
				}
			}

			Assert.That(checkedKeys, Is.GreaterThan(20), "the reader scan found the live Info fields (guards against a regex that matches nothing)");
		}

		static string RepoRoot()
		{
			var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + System.AppContext.BaseDirectory);
			return dir.FullName;
		}

		// Section name -> emitted keys. Child lines (three tabs, dictionary entries) are not keys and are skipped.
		static System.Collections.Generic.Dictionary<string, System.Collections.Generic.HashSet<string>> ParseSections(string yaml)
		{
			var result = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.HashSet<string>>(System.StringComparer.Ordinal);
			string section = null;
			foreach (var line in yaml.Split('\n'))
			{
				if (line.StartsWith("\t\t\t", System.StringComparison.Ordinal))
					continue;

				if (line.StartsWith("\t\t", System.StringComparison.Ordinal) && section != null)
				{
					var colon = line.IndexOf(':');
					if (colon > 2)
						result[section].Add(line.Substring(2, colon - 2));
				}
				else if (line.StartsWith("\t", System.StringComparison.Ordinal) && line.EndsWith(":", System.StringComparison.Ordinal))
				{
					section = line.Trim().TrimEnd(':');
					result[section] = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);
				}
				else if (!line.StartsWith("\t", System.StringComparison.Ordinal))
					section = null;
			}

			return result;
		}

		[Test]
		public void TheCommanderCoreNoLongerDelegatesToAGroundCommander()
		{
			// FRANS-PRUNE-01 delta: TryGetGroundDemandPoint had no live reader (its only readers were the pruned dormant modules), so it is deleted.
			var core = RepoFile(Frans + "FransCommanderCoreBotModule.cs");
			Assert.That(core, Does.Not.Contain("TryGetGroundDemandPoint"), "the dead demand-point surface is gone");
			Assert.That(core, Does.Not.Contain("GroundServices"), "no provider lookup for the removed Ground Commander");

			var general = RepoFile(Frans + "FransGeneralBotModule.cs");
			Assert.That(general, Does.Contain("IsGroundCombatActorType(contact.ActorType)"));
			Assert.That(general, Does.Not.Contain("groundCommanderService"));
		}
	}
}
