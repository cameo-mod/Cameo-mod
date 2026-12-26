using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// ATREIDES-ORNI-STRIKE-01: every support power of the loaded rules has what its code reads with First(level). No exception list.
	[TestFixture]
	public sealed class SupportPowerRuleset01Test
	{
		static readonly MiniYamlMirrorRuleset Rules =
			MiniYamlMirrorRuleset.FromRepo(MiniYamlMirror.FindRepoRoot(TestContext.CurrentContext.TestDirectory));

		static string Kind(string key) => key.Split('@')[0];

		static IEnumerable<(string Name, MiniYamlMirrorNode Power)> Powers()
		{
			foreach (var actor in Rules.Actors.Keys.Where(k => !k.StartsWith('^')))
				foreach (var t in Rules.Resolve(actor).Children)
				{
					var kind = Kind(t.Key);
					if ((kind.EndsWith("Power", StringComparison.Ordinal) || kind.EndsWith("PowerCA", StringComparison.Ordinal)
						|| kind.EndsWith("PowerRV", StringComparison.Ordinal) || kind.EndsWith("PowerAS", StringComparison.Ordinal))
						&& (t.Child("OrderName") != null || t.Child("Prerequisites") != null || t.Child("DisplayBeacon") != null))
						yield return (actor + " " + t.Key, t);
				}
		}

		static IEnumerable<string> Keys(MiniYamlMirrorNode power, string field) =>
			power.Child(field)?.Children.Select(c => c.Key) ?? [];

		// The engine throws when an image has no sequence of the asked name (SequenceSet), so the art must exist, not only the key.
		static bool HasSequence(string image, string sequence, int depth = 0)
		{
			var node = Rules.SequenceImage(image);
			if (node == null || depth > 8)
				return false;

			return node.Child(sequence) != null
				|| node.Children.Where(c => Kind(c.Key) == "Inherits").Any(c => HasSequence(c.Value, sequence, depth + 1));
		}

		[Test]
		public void EveryReachableLevelHasItsArt()
		{
			List<string> missing = [];
			var seen = 0;
			foreach (var (name, power) in Powers())
			{
				void Need(string image, string sequence)
				{
					seen++;
					if (sequence == null || !HasSequence(image, sequence))
						missing.Add($"{name}: image {image} has no sequence {sequence}");
				}

				var beacon = string.Equals(power.Get("DisplayBeacon"), "true", StringComparison.OrdinalIgnoreCase);
				var beaconImage = power.Get("BeaconImage") ?? "beacon";
				var levels = Keys(power, "Prerequisites").ToList();
				foreach (var level in levels)
				{
					Need(power.Get("IconImage") ?? "icon", power.Child("Icons")?.Child(level)?.Value);
					if (beacon)
						Need(beaconImage, power.Child("BeaconPosters")?.Child(level)?.Value);
				}

				if (!beacon || levels.Count == 0)
					continue;

				// The clock is played with every poster; the other three only when they are set.
				Need(beaconImage, power.Get("ClockSequence"));
				foreach (var field in new[] { "ArrowSequence", "CircleSequence", "BeaconSequence" })
					if (power.Get(field) != null)
						Need(beaconImage, power.Get(field));
			}

			Assert.That(seen, Is.GreaterThan(0));
			Assert.That(missing, Is.Empty);
		}

		[Test]
		public void EveryReachableLevelHasIconNameDescriptionAndPoster()
		{
			List<string> missing = [];
			var seen = 0;
			foreach (var (name, power) in Powers())
			{
				seen++;
				List<string> fields = ["Icons", "Names", "Descriptions"];
				if (string.Equals(power.Get("DisplayBeacon"), "true", StringComparison.OrdinalIgnoreCase))
					fields.Add("BeaconPosters");

				foreach (var level in Keys(power, "Prerequisites"))
					foreach (var field in fields)
						if (!Keys(power, field).Contains(level))
							missing.Add($"{name}: {field} level {level}");
			}

			Assert.That(seen, Is.GreaterThan(0));
			Assert.That(missing, Is.Empty);
		}

		[Test]
		public void EveryAirstrikeAircraftExistsAndCanBomb()
		{
			List<string> wrong = [];
			var seen = 0;
			foreach (var (name, power) in Powers())
			{
				var kind = Kind(power.Key);
				IEnumerable<string> aircraft;
				string[] attacks;
				if (kind is "AirstrikePower" or "AirstrikePowerRV")
				{
					aircraft = power.Child("UnitTypes")?.Children.Select(c => c.Value) ?? [];
					attacks = ["AttackBomber"];
					foreach (var level in Keys(power, "Prerequisites"))
						if (!Keys(power, "UnitTypes").Contains(level) || !Keys(power, "SquadSizes").Contains(level))
							wrong.Add($"{name}: UnitTypes or SquadSizes level {level}");
				}
				else if (kind == "ClassicAirstrikePower")
				{
					aircraft = Keys(power, "Squad").Select(Kind);
					attacks = ["AttackBomber", "AttackBomberCA"];
				}
				else
					continue;

				foreach (var unit in aircraft)
				{
					seen++;
					if (Rules.Actor(unit) == null)
						wrong.Add($"{name}: no actor {unit}");
					else if (!Rules.Resolve(unit).Children.Any(c => attacks.Contains(Kind(c.Key))))
						wrong.Add($"{name}: {unit} has no {string.Join(" or ", attacks)}");
				}
			}

			Assert.That(seen, Is.GreaterThan(0));
			Assert.That(wrong, Is.Empty);
		}
	}
}
