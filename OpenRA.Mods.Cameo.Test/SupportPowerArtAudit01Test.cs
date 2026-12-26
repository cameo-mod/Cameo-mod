using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class SupportPowerArtAudit01Test
	{
		static readonly MiniYamlMirrorRuleset Rules =
			MiniYamlMirrorRuleset.FromRepo(MiniYamlMirror.FindRepoRoot(TestContext.CurrentContext.TestDirectory));

		static string Kind(string key) => key.Split('@')[0];

		static bool HasSequence(MiniYamlMirrorRuleset rules, string image, string sequence, bool prefix, int depth = 0)
		{
			var node = rules.SequenceImage(image);
			if (node == null || depth > 16)
				return false;

			return node.Children.Any(c => prefix ? c.Key.StartsWith(sequence, StringComparison.Ordinal) : c.Key == sequence)
				|| node.Children.Where(c => Kind(c.Key) == "Inherits")
					.Any(c => HasSequence(rules, c.Value, sequence, prefix, depth + 1));
		}

		static object Value(MiniYamlMirrorNode power, FieldInfo field, object defaults)
		{
			var setting = power.Child(field.Name);
			if (setting == null)
				return field.GetValue(defaults);

			if (field.FieldType == typeof(string))
				return string.IsNullOrEmpty(setting.Value) ? null : setting.Value;
			if (field.FieldType == typeof(string[]))
				return setting.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			if (field.FieldType == typeof(ImmutableArray<string>))
				return FieldLoader.GetValue<ImmutableArray<string>>(field.Name, setting.Value);

			throw new InvalidOperationException($"Unsupported sequence field {field.DeclaringType}.{field.Name}");
		}

		static IEnumerable<string> Strings(object value)
		{
			if (value is string text)
				return [text];
			if (value is IEnumerable<string> texts)
				return texts;
			if (value == null)
				return [];
			throw new InvalidOperationException($"Unsupported sequence value type {value.GetType()}");
		}

		static bool MissingImage(bool allowNullImage, object sequences) =>
			!allowNullImage && Strings(sequences).Any(s => !string.IsNullOrEmpty(s));

		[Test]
		public void EverySupportPowerImageReferenceHasItsSequences()
		{
			var root = MiniYamlMirror.FindRepoRoot(TestContext.CurrentContext.TestDirectory);
			var mod = MiniYamlMirror.LoadFile(Path.Combine(root, "mods", "cameo", "mod.yaml"));
			var names = mod.First(n => n.Key == "Assemblies").Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			var assemblies = names.Select(n => Assembly.Load(Path.GetFileNameWithoutExtension(n))).Distinct();
			var types = assemblies.SelectMany(a => a.GetTypes())
				.Where(t => !t.IsAbstract && typeof(SupportPowerInfo).IsAssignableFrom(t) && t.Name.EndsWith("Info", StringComparison.Ordinal))
				.ToDictionary(t => t.Name[..^4], StringComparer.Ordinal);
			var issues = new List<string>();
			var seen = 0;
			var china = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var actor in Rules.Actors.Keys.Where(k => !k.StartsWith('^')))
				foreach (var power in Rules.Resolve(actor).Children)
				{
					if (!types.TryGetValue(Kind(power.Key), out var type))
						continue;

					if (actor.Equals("china_nuclearsilo", StringComparison.OrdinalIgnoreCase)
						|| actor.Equals("china_leangnuclearsilo", StringComparison.OrdinalIgnoreCase))
						china.Add(actor);
					var defaults = Activator.CreateInstance(type, nonPublic: true);
					foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public))
					{
						var reference = field.GetCustomAttribute<SequenceReferenceAttribute>(true);
						if (reference == null || string.IsNullOrEmpty(reference.ImageReference))
							continue;
						seen++;
						var imageField = type.GetField(reference.ImageReference);
						if (imageField == null)
						{
							issues.Add($"{actor} {power.Key}: missing image field {reference.ImageReference}");
							continue;
						}

						var image = Value(power, imageField, defaults) as string;
						if (string.IsNullOrEmpty(image))
						{
							if (MissingImage(reference.AllowNullImage, Value(power, field, defaults)))
								issues.Add($"{actor} {power.Key}: missing {imageField.Name}");
							continue;
						}

						if (reference.DictionaryReference != LintDictionaryReference.None)
							throw new InvalidOperationException($"Unhandled dictionary sequence field {type.Name}.{field.Name}");
						foreach (var sequence in Strings(Value(power, field, defaults)).Where(s => !string.IsNullOrEmpty(s)))
							if (!HasSequence(Rules, image, sequence, reference.Prefix))
								issues.Add($"{actor} {power.Key}: {image}.{sequence} ({field.Name}) missing");
					}
				}

			Assert.That(china, Does.Contain("china_nuclearsilo").And.Contain("china_leangnuclearsilo"));
			Assert.That(seen, Is.GreaterThan(0));
			Assert.That(issues, Is.Empty, string.Join(Environment.NewLine, issues));
		}

		[Test]
		public void MissingImageAndMissingSequenceAreNotAccepted()
		{
			var rules = MiniYamlMirrorRuleset.FromTexts([], [], [("seq.yaml", "rocket:\n\tup: rocketup\n")]);
			Assert.That(HasSequence(rules, "rocket", "up", false), Is.True);
			Assert.That(HasSequence(rules, "rocket", "down", false), Is.False);
			Assert.That(HasSequence(rules, "missing", "up", false), Is.False);
			Assert.That(MissingImage(false, null), Is.False);
			Assert.That(MissingImage(false, "active"), Is.True);
			Assert.That(MissingImage(true, "active"), Is.False);
		}

		[Test]
		public void ExplicitDirectionalArrowsAreRead()
		{
			var power = new MiniYamlMirrorNode("power", "", [new MiniYamlMirrorNode("Arrows", "arrow-t, arrow-r")]);
			var field = typeof(DirectionalSupportPowerInfo).GetField("Arrows");
			Assert.That(Strings(Value(power, field, null)), Is.EqualTo(new[] { "arrow-t", "arrow-r" }));
		}
	}
}
