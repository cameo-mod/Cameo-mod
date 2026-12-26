using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class PassengerMuzzleSequence01Test
	{
		static readonly string Root = MiniYamlMirror.FindRepoRoot(TestContext.CurrentContext.TestDirectory);
		static readonly MiniYamlMirrorRuleset Rules = MiniYamlMirrorRuleset.FromRepo(Root);

		static HashSet<string> Values(string value) => (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);

		static void FoldSequences(MiniYamlMirrorRuleset rules, string image, HashSet<string> keys, int depth = 0)
		{
			var node = rules.SequenceImage(image);
			if (node == null)
				throw new InvalidOperationException($"Missing sequence parent: {image}");
			if (depth > 32)
				throw new InvalidOperationException($"Sequence inheritance cycle: {image}");
			foreach (var child in node.Children)
				if (child.Key == "Inherits" || child.Key.StartsWith("Inherits@", StringComparison.Ordinal))
				{
					var parent = new HashSet<string>(StringComparer.Ordinal);
					FoldSequences(rules, child.Value, parent, depth + 1);
					keys.UnionWith(parent);
				}
				else if (child.Key.StartsWith('-'))
				{
					if (!keys.Remove(child.Key[1..]))
						throw new InvalidOperationException($"Invalid sequence removal: {image}.{child.Key}");
				}
				else
					keys.Add(child.Key);
		}

		static bool HasSequence(MiniYamlMirrorRuleset rules, string image, string sequence)
		{
			if (rules.SequenceImage(image) == null)
				return false;
			var keys = new HashSet<string>(StringComparer.Ordinal);
			FoldSequences(rules, image, keys);
			return keys.Contains(sequence);
		}

		static List<string> Missing(MiniYamlMirrorRuleset rules)
		{
			var resolved = rules.Actors.Keys.Where(k => !k.StartsWith('^'))
				.Select(k => (Name: k, Actor: rules.Resolve(k))).ToArray();
			var failures = new HashSet<string>(StringComparer.Ordinal);
			foreach (var host in resolved)
				foreach (var attack in host.Actor.ChildrenNamed("AttackGarrisoned").Concat(host.Actor.ChildrenNamed("AttackOpenTopped")))
				{
					var names = Values(attack.Get("Armaments") ?? "primary, secondary");
					foreach (var cargo in host.Actor.ChildrenNamed("Cargo"))
					{
						var types = Values(cargo.Get("Types"));
						foreach (var passenger in resolved)
							foreach (var info in passenger.Actor.ChildrenNamed("Passenger").Concat(passenger.Actor.ChildrenNamed("GarrisonPassenger")))
							{
								if (!types.Contains(info.Get("CargoType") ?? ""))
									continue;
								var render = passenger.Actor.Child("RenderSprites");
								if (render == null)
									continue;
								var images = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { render.Get("Image") ?? passenger.Name };
								var factionImages = render.Child("FactionImages");
								if (factionImages != null)
									foreach (var entry in factionImages.Children) images.Add(entry.Value);
								foreach (var arm in passenger.Actor.ChildrenNamed("Armament"))
								{
									var sequence = arm.Get("MuzzleSequence");
									if (sequence == null || !names.Contains(arm.Get("Name") ?? "primary"))
										continue;
									foreach (var image in images)
										if (!HasSequence(rules, image, sequence))
											failures.Add($"{host.Name}: {passenger.Name} {arm.Key} {image}.{sequence}");
								}
							}
					}
				}
			return failures.OrderBy(s => s, StringComparer.Ordinal).ToList();
		}

		[Test]
		public void EveryCargoCompatiblePassengerMuzzleExists()
		{
			Assert.That(new AttackGarrisonedInfo().Armaments, Is.EqualTo(new[] { "primary", "secondary" }));
			Assert.That(new ArmamentInfo().Name, Is.EqualTo("primary"));
			var errors = Missing(Rules);
			Assert.That(errors, Is.Empty, string.Join(Environment.NewLine, errors));
		}

		[Test]
		public void MissingPrimaryPassengerMuzzleIsRejected()
		{
			var rules = MiniYamlMirrorRuleset.FromTexts(
				[("rules.yaml", "cycle:\n\tAttackGarrisoned:\n\t\tArmaments: primary\n\tCargo:\n\t\tTypes: Infantry\nrebel:\n\tRenderSprites:\n\tPassenger:\n\t\tCargoType: Infantry\n\tArmament:\n\t\tMuzzleSequence: field-muzzle\n")],
				[], [("sequences.yaml", "rebel:\n\tgarrison-muzzle: garrison\n")]);
			Assert.That(Missing(rules), Has.Count.EqualTo(1));
		}

		[Test]
		public void OpenToppedHostAlsoChecksPassengerMuzzle()
		{
			var rules = MiniYamlMirrorRuleset.FromTexts(
				[("rules.yaml", "bus:\n\tAttackOpenTopped:\n\t\tArmaments: garrisoned\n\tCargo:\n\t\tTypes: Infantry\nrebel:\n\tRenderSprites:\n\tPassenger:\n\t\tCargoType: Infantry\n\tArmament:\n\t\tName: garrisoned\n\t\tMuzzleSequence: missing\n")],
				[], [("sequences.yaml", "rebel:\n\tidle: idle\n")]);
			Assert.That(Missing(rules), Has.Count.EqualTo(1));
		}

		[Test]
		public void SequenceRemovalAfterDefinitionIsRespected()
		{
			var rules = MiniYamlMirrorRuleset.FromTexts([], [], [("sequences.yaml", "rebel:\n\tmuzzle: muzzle\n\t-muzzle:\n")]);
			Assert.That(HasSequence(rules, "rebel", "muzzle"), Is.False);
		}
	}
}
