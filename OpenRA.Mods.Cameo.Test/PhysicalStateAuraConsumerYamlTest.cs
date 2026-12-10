#region Copyright & License Information
/*
* Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
* This file is part of OpenRA Combined Arms, which is free software.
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

namespace OpenRA.Mods.Cameo.Test
{
	// AURA-03 yaml wiring pins. The EnemyProximity aura is consumer-driven: the source charges only the actors that carry an active
	// PhysicalStateAuraConsumer. Every template that READS the state must therefore turn its consumer on with the same upgrade
	// condition that shows its bar, and the conditions must be exactly the unlocks the EnemyProximityUpgradeWatcher lists. The engine
	// behaviour is covered by PhysicalStateAuraConsumerTest in the engine test project.
	[TestFixture]
	public sealed class PhysicalStateAuraConsumerYamlTest
	{
		static string Packaging(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "packaging", file)).Replace("\r\n", "\n");

		sealed class Node
		{
			public string Name;
			public string Value;
			public readonly List<string> Lines = [];
		}

		static List<Node> TopLevel(string text)
		{
			var result = new List<Node>();
			Node current = null;
			foreach (var line in text.Split('\n'))
			{
				var t = line.TrimEnd();
				if (t.Length > 0 && line[0] != '\t' && line[0] != ' ' && line[0] != '#' && t.EndsWith(':'))
				{
					current = new Node { Name = t.TrimEnd(':') };
					result.Add(current);
					continue;
				}

				current?.Lines.Add(line);
			}

			return result;
		}

		static List<Node> SubNodes(Node node)
		{
			var result = new List<Node>();
			Node current = null;
			foreach (var line in node.Lines)
			{
				if (line.Length > 1 && line[0] == '\t' && line[1] != '\t' && line[1] != '#' && line[1] != ' ')
				{
					var text = line.Substring(1).TrimEnd();
					var colon = text.IndexOf(':');
					current = new Node { Name = colon < 0 ? text : text.Substring(0, colon), Value = colon < 0 ? "" : text.Substring(colon + 1).Trim() };
					result.Add(current);
					continue;
				}

				current?.Lines.Add(line);
			}

			return result;
		}

		static string Field(Node sub, string field)
		{
			var prefix = "\t\t" + field + ":";
			var hits = sub.Lines.Where(l => l.StartsWith(prefix, StringComparison.Ordinal)).ToList();
			Assert.That(hits.Count, Is.LessThanOrEqualTo(1), sub.Name + " sets " + field + " more than once");
			return hits.Count == 0 ? null : hits[0].Substring(prefix.Length).Trim();
		}

		static string[] Items(string value) => value.Split(',').Select(v => v.Trim()).Where(v => v.Length > 0).ToArray();

		// The terms of a condition expression that is a plain OR of names, as the upgrade conditions are.
		static string[] OrTerms(string expression) => expression.Split("||").Select(v => v.Trim()).Where(v => v.Length > 0).ToArray();

		static Node TopNode(string text, string name)
		{
			var nodes = TopLevel(text).Where(n => n.Name == name).ToList();
			Assert.That(nodes.Count, Is.EqualTo(1), name + " must be defined exactly once in its file");
			return nodes[0];
		}

		static readonly string[] ConsumerFiles =
		[
			"redalert2.yaml", "ra2-shared-templates.yaml", "ra2-allies-templates.yaml", "ra2-yuri-templates.yaml",
		];

		// The reader templates: every top-level node of the four reader files that inherits ^EnemyInProximity.
		static List<Node> ReaderTemplates() =>
			ConsumerFiles.SelectMany(f => TopLevel(Packaging(f)))
				.Where(n => SubNodes(n).Any(s => s.Name.StartsWith("Inherits", StringComparison.Ordinal) && s.Value == "^EnemyInProximity"))
				.ToList();

		static Node Single(Node template, string name)
		{
			var subs = SubNodes(template).Where(s => s.Name == name).ToList();
			Assert.That(subs.Count, Is.EqualTo(1), template.Name + " must have exactly one " + name);
			return subs[0];
		}

		[Test]
		public void TheAuraIsConsumerDrivenAndTheInfantryOverrideDoesNotRestateIt()
		{
			var defaults = Packaging("defaults.yaml");
			var aura = Single(TopNode(defaults, "^EnemyInProximity"), "PhysicalStateAura@EnemyProximity");
			Assert.That(Field(aura, "ConsumerDriven"), Is.EqualTo("true"), "armed in yaml, off (false) in code");

			var overrides = TopLevel(defaults)
				.Where(n => n.Name != "^EnemyInProximity")
				.SelectMany(n => SubNodes(n).Where(s => s.Name == "PhysicalStateAura@EnemyProximity"))
				.ToList();
			Assert.That(overrides.Count, Is.EqualTo(1), "the infantry override");
			Assert.That(Field(overrides[0], "ConsumerDriven"), Is.Null, "the override keeps only its amounts");
		}

		[Test]
		public void TheDefaultConsumerIsOffAndReachesAsFarAsTheLargestBand()
		{
			var template = TopNode(Packaging("defaults.yaml"), "^EnemyInProximity");
			var consumer = Single(template, "PhysicalStateAuraConsumer@EnemyProximity");
			Assert.That(Field(consumer, "PhysicalStateName"), Is.EqualTo("EnemyProximity"));
			Assert.That(Field(consumer, "RequiresCondition"), Is.EqualTo("EnemyProximityEnabled"), "off unless a reader template turns it on");

			var aura = Single(template, "PhysicalStateAura@EnemyProximity");
			var largestBand = Items(Field(aura, "FalloffRanges")).Select(int.Parse).Max();
			Assert.That(int.Parse(Field(consumer, "Range")), Is.GreaterThanOrEqualTo(largestBand), "a source out of the consumer's reach would never be found");
		}

		[Test]
		public void EveryReaderTemplateTurnsItsConsumerOnWithTheUpgradeThatShowsItsBar()
		{
			var readers = ReaderTemplates();
			Assert.That(readers.Count, Is.EqualTo(6), "reader templates: " + string.Join(", ", readers.Select(c => c.Name)));

			foreach (var reader in readers)
			{
				var consumer = Single(reader, "PhysicalStateAuraConsumer@EnemyProximity");
				var bar = Single(reader, "PhysicalStateBar@EnemyProximity");
				var condition = Field(consumer, "RequiresCondition");
				Assert.That(condition, Is.Not.Null.And.Not.Empty, reader.Name);
				Assert.That(condition, Is.EqualTo(Field(bar, "RequiresCondition")), reader.Name + ": the consumer is active exactly while the bar is shown");

				var granted = SubNodes(reader)
					.Where(s => s.Name.StartsWith("GrantConditionOnPrerequisite@", StringComparison.Ordinal))
					.Select(s => Field(s, "Condition"))
					.ToList();
				Assert.That(granted, Is.Not.Empty, reader.Name);
				Assert.That(OrTerms(condition), Is.SupersetOf(granted), reader.Name + ": its own upgrade turns its consumer on");
			}
		}

		[Test]
		public void TheConsumerConditionsAreExactlyTheUnlocksTheWatcherLists()
		{
			var conditions = new SortedSet<string>(StringComparer.Ordinal);
			foreach (var reader in ReaderTemplates())
				foreach (var term in OrTerms(Field(Single(reader, "PhysicalStateAuraConsumer@EnemyProximity"), "RequiresCondition")))
					conditions.Add(term);

			var player = TopNode(Packaging("player.yaml"), "Player");
			var watcher = SubNodes(player).Single(s => s.Name == "EnemyProximityUpgradeWatcher");
			var unlocks = new SortedSet<string>(Items(Field(watcher, "Prerequisites")), StringComparer.Ordinal);

			Assert.That(conditions, Is.EqualTo(unlocks), "player.yaml EnemyProximityUpgradeWatcher.Prerequisites vs the consumer conditions");
			Assert.That(unlocks.Count, Is.EqualTo(5));
		}
	}
}
