#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// TECH-CONTEST-01 (c), Commit A (design 97587070; Sonnet PASS e2cc3829 with conditions 1-4). The marker family is read from the
	// shipped yaml under mods/cameo (every pack in the repo) by a text inheritance walk, so coverage is pinned without a world.
	// Scope: the walk sees every pack in the repo; the first DEV load of the real loaded set is a separate gate before the arm.
	[TestFixture]
	public sealed class TechSiteMarkerTest
	{
		const string Marker = "TechSiteMarker";
		const string TechBuilding = "^TechBuilding";

		sealed class ActorText
		{
			public readonly List<string> Parents = new();
			public readonly HashSet<string> Own = new(StringComparer.OrdinalIgnoreCase);
			public readonly HashSet<string> Removed = new(StringComparer.OrdinalIgnoreCase);
		}

		static string RepoRoot()
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "the repo root (mod.config) is found above the test output");
			return dir.FullName;
		}

		// Scope = what the game loads: the uncommented Rules: entries of mods/cameo/mod.yaml, plus every ContentPacks yaml (the lobby
		// picks packs). Commented-out rule files (darkreign, lostunits, wh40k, redalert2) are not loaded and are not read.
		static IEnumerable<string> LoadedYamlFiles()
		{
			var cameo = Path.Combine(RepoRoot(), "mods", "cameo");
			var rules = File.ReadAllLines(Path.Combine(cameo, "mod.yaml"))
				.SkipWhile(l => !l.StartsWith("Rules:", StringComparison.Ordinal))
				.Skip(1)
				.TakeWhile(l => l.Length == 0 || l[0] == '\t' || l[0] == '#')
				.Select(l => l.Trim())
				.Where(l => l.StartsWith("cameo|", StringComparison.Ordinal) && l.EndsWith(".yaml", StringComparison.Ordinal))
				.Select(l => Path.Combine(cameo, l["cameo|".Length..].Replace('/', Path.DirectorySeparatorChar)));

			var packs = Directory.EnumerateFiles(Path.Combine(cameo, "ContentPacks"), "*.yaml", SearchOption.AllDirectories);
			return rules.Concat(packs).Where(File.Exists).ToArray();
		}

		static Dictionary<string, ActorText> LoadActors()
		{
			var actors = new Dictionary<string, ActorText>(StringComparer.OrdinalIgnoreCase);
			foreach (var file in LoadedYamlFiles())
			{
				ActorText current = null;
				foreach (var raw in File.ReadAllLines(file))
				{
					var text = raw.TrimEnd();
					var hash = text.IndexOf('#');
					if (hash > 0 && char.IsWhiteSpace(text[hash - 1]))
						text = text[..hash].TrimEnd();

					if (text.Length == 0)
						continue;

					var body = text.TrimStart('\t', ' ');
					var depth = raw.Length - raw.TrimStart('\t').Length;
					if (depth == 0)
					{
						current = null;
						if (body.EndsWith(':') && !body.Contains(": "))
						{
							var name = body[..^1];
							if (!actors.TryGetValue(name, out current))
								actors[name] = current = new ActorText();
						}

						continue;
					}

					if (current == null || depth != 1)
						continue;

					var colon = body.IndexOf(':');
					var key = (colon >= 0 ? body[..colon] : body).Trim();
					if (key.StartsWith("Inherits", StringComparison.Ordinal))
					{
						var value = colon >= 0 ? body[(colon + 1)..] : string.Empty;
						foreach (var parent in value.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0))
							current.Parents.Add(parent);
					}
					else if (key.StartsWith('-'))
						current.Removed.Add(key[1..]);
					else
						current.Own.Add(key);
				}
			}

			return actors;
		}

		static bool HasMarker(string name, Dictionary<string, ActorText> actors, HashSet<string> visiting)
		{
			if (!actors.TryGetValue(name, out var actor) || !visiting.Add(name))
				return false;

			try
			{
				if (actor.Removed.Contains(Marker))
					return false;

				if (actor.Own.Contains(Marker))
					return true;

				return actor.Parents.Any(p => HasMarker(p, actors, visiting));
			}
			finally
			{
				visiting.Remove(name);
			}
		}

		static bool HasTrait(string name, string trait, Dictionary<string, ActorText> actors, HashSet<string> visiting)
		{
			if (!actors.TryGetValue(name, out var actor) || !visiting.Add(name))
				return false;

			try
			{
				if (actor.Removed.Contains(trait))
					return false;

				if (actor.Own.Contains(trait))
					return true;

				return actor.Parents.Any(p => HasTrait(p, trait, actors, visiting));
			}
			finally
			{
				visiting.Remove(name);
			}
		}

		static bool HasTrait(string name, string trait, Dictionary<string, ActorText> actors) =>
			HasTrait(name, trait, actors, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

		static bool InheritsTechBuilding(string name, Dictionary<string, ActorText> actors, HashSet<string> visiting)
		{
			if (!actors.TryGetValue(name, out var actor) || !visiting.Add(name))
				return false;

			try
			{
				return actor.Parents.Any(p => p.Equals(TechBuilding, StringComparison.OrdinalIgnoreCase) || InheritsTechBuilding(p, actors, visiting));
			}
			finally
			{
				visiting.Remove(name);
			}
		}

		static HashSet<string> Family(Dictionary<string, ActorText> actors) =>
			new(actors.Keys.Where(k => !k.StartsWith('^') && InheritsTechBuilding(k, actors, new HashSet<string>(StringComparer.OrdinalIgnoreCase))), StringComparer.OrdinalIgnoreCase);

		static HashSet<string> Marked(Dictionary<string, ActorText> actors) =>
			new(actors.Keys.Where(k => !k.StartsWith('^') && HasMarker(k, actors, new HashSet<string>(StringComparer.OrdinalIgnoreCase))), StringComparer.OrdinalIgnoreCase);

		[Test]
		public void MarkerIsAPureInfoTraitInheritedOnlyFromTechBuilding()
		{
			var interfaces = typeof(TechSiteMarkerInfo).GetInterfaces().Select(i => i.Name);
			Assert.That(interfaces.Any(n => n.StartsWith("ITick", StringComparison.Ordinal) || n.StartsWith("INotify", StringComparison.Ordinal)), Is.False,
				"condition 1: no tick and no notifications");
			Assert.That(typeof(TraitInfo).IsAssignableFrom(typeof(TechSiteMarkerInfo)), Is.True);

			var actors = LoadActors();
			var declaredOn = actors.Where(a => a.Value.Own.Contains(Marker)).Select(a => a.Key).ToArray();
			Assert.That(declaredOn, Is.EquivalentTo(new[] { TechBuilding }), "condition 1: one yaml line, on ^TechBuilding only");
		}

		[Test]
		public void FamilyIsExactlyTheMarkedSetIncludingHusks()
		{
			var actors = LoadActors();
			var family = Family(actors);
			var marked = Marked(actors);

			Assert.That(marked, Is.EquivalentTo(family), "condition 2: every ^TechBuilding descendant, husks included, carries the marker and nothing else does");
			Assert.That(family.Count, Is.EqualTo(43), "every ^TechBuilding descendant: 38 tech sites (22 cameo + 16 RA2, husks included) + 5 non-capturable (AMMOBOX1-3, BARL, BRL3)");

			var sites = new HashSet<string>(family.Where(f => HasTrait(f, "Capturable", actors) && !HasTrait(f, "Buildable", actors)), StringComparer.OrdinalIgnoreCase);
			Assert.That(sites.Count, Is.EqualTo(38), "tech sites are capturable and not buildable: the placed-capturable basis");
			Assert.That(sites, Does.Contain("OILB"), "the oil derrick is a tech site");
			Assert.That(sites, Does.Contain("OILB.Husk"), "condition 3: the destroyed husk keeps the marker");
			Assert.That(sites, Does.Contain("ra2caoild"), "the RA2 oil derrick (loaded pack)");
			Assert.That(sites, Does.Contain("ra2caoild.husk"), "condition 3: the RA2 husk keeps the marker");
		}

		[Test]
		public void JunkHusksAndDefencesAreOutOfTheFamily()
		{
			var actors = LoadActors();
			var family = Family(actors);
			var marked = Marked(actors);
			var junk = new[] { "TECHBCANNON", "TECHBCANNON2", "junv01.husk", "snov01.husk", "temv01.husk", "winv01.husk", "V01.Husk", "ARCO.Husk" };

			foreach (var name in junk)
			{
				Assert.That(actors.ContainsKey(name), Is.True, name + " exists in the shipped yaml, so the exclusion is tested for real");
				Assert.That(family, Does.Not.Contain(name), name + " is not a tech site (no ^TechBuilding ancestor)");
				Assert.That(marked, Does.Not.Contain(name), name + " does not carry the marker");
			}
		}

		[Test]
		public void FailClosedReadNeedsInfoAndTheFogHonestPath()
		{
			// infoKnown, hidden, shrouded, liveInView, frozenPresent, frozenShown, frozenValid
			Assert.That(TechContestRules.IsReadableTechSite(true, false, false, true, false, false, false), Is.True, "live in view, no fogged entry");
			Assert.That(TechContestRules.IsReadableTechSite(true, false, false, false, true, true, true), Is.True, "a shown, valid fogged ghost");
			Assert.That(TechContestRules.IsReadableTechSite(false, false, false, true, false, false, false), Is.False, "unknown info: never a target");
			Assert.That(TechContestRules.IsReadableTechSite(true, true, false, true, false, false, false), Is.False, "hidden: skipped");
			Assert.That(TechContestRules.IsReadableTechSite(true, false, true, false, true, true, true), Is.False, "shrouded: skipped");
			Assert.That(TechContestRules.IsReadableTechSite(true, false, false, false, true, true, false), Is.False, "frozen entry with no owner (IsValid false): never neutral");
			Assert.That(TechContestRules.IsReadableTechSite(true, false, false, false, true, false, true), Is.False, "a ghost that is not shown is not read");
			Assert.That(TechContestRules.IsReadableTechSite(true, false, false, false, false, false, false), Is.False, "never seen: not a target, neutral is not inferred");
		}
	}
}
