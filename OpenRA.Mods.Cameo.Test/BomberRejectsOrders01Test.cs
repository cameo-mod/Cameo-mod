using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// AttackBomber only takes targets from the script that flies the plane: an attack order from a player or a bot ends the game.
	// A plane that can be selected therefore has to refuse the order at all times.
	[TestFixture]
	public sealed class BomberRejectsOrders01Test
	{
		static readonly string Root = MiniYamlMirror.FindRepoRoot(TestContext.CurrentContext.TestDirectory);
		static readonly MiniYamlMirrorRuleset Rules = MiniYamlMirrorRuleset.FromRepo(Root);

		static HashSet<string> Values(string value) => (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);

		// RejectsOrdersExts.AcceptsOrder, counting only the traits that are never disabled.
		static bool Accepts(MiniYamlMirrorNode actor, string order)
		{
			var traits = actor.ChildrenNamed("RejectsOrders").Where(t => t.Get("RequiresCondition") == null).ToArray();
			if (traits.Length == 0 || traits.Any(t => Values(t.Get("Except")).Contains(order)))
				return true;
			if (traits.Any(t => Values(t.Get("Reject")).Contains(order)))
				return false;
			return traits.Any(t => Values(t.Get("Reject")).Count > 0);
		}

		static List<string> TakingOrders(MiniYamlMirrorRuleset rules)
		{
			var failures = new List<string>();
			foreach (var name in rules.Actors.Keys.Where(k => !k.StartsWith('^')))
			{
				var actor = rules.Resolve(name);
				if (!actor.ChildrenNamed("AttackBomber").Any() || !actor.ChildrenNamed("Selectable").Any())
					continue;
				foreach (var order in new[] { "Attack", "ForceAttack" })
					if (Accepts(actor, order))
						failures.Add($"{name} takes the {order} order");
			}

			return failures.OrderBy(s => s, StringComparer.Ordinal).ToList();
		}

		[Test]
		public void NoSelectableBomberTakesAnAttackOrder()
		{
			var errors = TakingOrders(Rules);
			Assert.That(errors, Is.Empty, string.Join(Environment.NewLine, errors));
		}

		[Test]
		public void BomberWithoutAPermanentRefusalIsRejected()
		{
			var rules = MiniYamlMirrorRuleset.FromTexts(
				[("rules.yaml", "open:\n\tSelectable:\n\tAttackBomber:\nsometimes:\n\tSelectable:\n\tAttackBomber:\n\tRejectsOrders@chaos:\n\t\tRequiresCondition: gas\n" +
					"closed:\n\tSelectable:\n\tAttackBomber:\n\tRejectsOrders:\nhidden:\n\tAttackBomber:\n")],
				[], []);
			Assert.That(TakingOrders(rules), Has.Count.EqualTo(4));
		}
	}
}
