using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// A paratrooper power looks its drop list and its plane up by name when it is called; a name with no actor ends the game there.
	[TestFixture]
	public sealed class ParadropActorExists01Test
	{
		static readonly string Root = MiniYamlMirror.FindRepoRoot(TestContext.CurrentContext.TestDirectory);
		static readonly MiniYamlMirrorRuleset Rules = MiniYamlMirrorRuleset.FromRepo(Root);

		static IEnumerable<string> Names(string value) => (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

		static List<string> Missing(MiniYamlMirrorRuleset rules)
		{
			// The engine lowercases these names before it looks them up.
			var actors = rules.Actors.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
			var failures = new HashSet<string>(StringComparer.Ordinal);
			foreach (var name in rules.Actors.Keys.Where(k => !k.StartsWith('^')))
				foreach (var power in rules.Resolve(name).ChildrenNamed("ParatroopersPower"))
					foreach (var field in new[] { "DropItems", "UnitTypes" })
					{
						var levels = power.Child(field);
						if (levels == null)
							continue;
						foreach (var level in levels.Children)
							foreach (var item in Names(level.Value))
								if (!actors.Contains(item))
									failures.Add($"{name}: {power.Key}.{field} level {level.Key} names {item}");
					}

			return failures.OrderBy(s => s, StringComparer.Ordinal).ToList();
		}

		[Test]
		public void EveryParadroppedActorExists()
		{
			var errors = Missing(Rules);
			Assert.That(errors, Is.Empty, string.Join(Environment.NewLine, errors));
		}

		[Test]
		public void MissingDroppedActorAndPlaneAreRejected()
		{
			var rules = MiniYamlMirrorRuleset.FromTexts(
				[("rules.yaml", "airport:\n\tParatroopersPower@drop:\n\t\tDropItems:\n\t\t\t1: Soldier\n\t\t\t2: soldier, nobody\n\t\tUnitTypes:\n\t\t\t1: noplane\nsoldier:\n\tValued:\n")],
				[], []);
			Assert.That(Missing(rules), Has.Count.EqualTo(2));
		}
	}
}
