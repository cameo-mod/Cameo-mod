#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.UtilityCommands
{
	// TARGETTYPE-LINT-01 (report-only). Checks target-type names against the miniyaml-RESOLVED ruleset
	// (ActorInfo.GetAllTargetTypes, WeaponInfo/Warhead ValidTargets and InvalidTargets), not against a text scan.
	//   Reverse: every ValidTargets / InvalidTargets token on a resolved weapon or warhead must be a declared target type.
	//   Forward (optional, needs a source root): every target-type literal in CA/Cameo source must be a declared target type.
	// Writes one TSV row per problem; never fails. Usage: --target-type-lint <out.tsv> [sourceRoot]
	sealed class TargetTypeLintCommand : IUtilityCommand
	{
		string IUtilityCommand.Name => "--target-type-lint";

		bool IUtilityCommand.ValidateArguments(string[] args) => args.Length >= 2;

		[Desc("<out.tsv> [sourceRoot]",
			"Report-only target-type lint against the resolved ruleset (reverse: yaml tokens; forward: C# literals when sourceRoot is given).")]
		void IUtilityCommand.Run(Utility utility, string[] args)
		{
			var modData = Game.ModData = utility.ModData;
			var rules = modData.DefaultRules;
			var outPath = args[1];
			var sourceRoot = args.Length > 2 ? args[2] : null;

			// Declared target types: the union over every resolved actor's Targetable traits.
			var declared = new HashSet<string>(StringComparer.Ordinal);
			foreach (var ai in rules.Actors)
				foreach (var name in ai.Value.GetAllTargetTypes())
					declared.Add(name);

			var rows = new List<string> { "direction\ttoken\tclass\tnearest_declared\tsites" };

			// Reverse check. Each filter list is classified: an unresolved token in a list that also holds a resolved token
			// is a dead alternative (warning); an unresolved token that is the only filter is a consumer-effect error.
			void CheckList(string site, IEnumerable<string> tokens)
			{
				var all = tokens.ToList();
				var unresolved = all.Where(t => !declared.Contains(t)).ToList();
				foreach (var t in unresolved)
				{
					var kind = all.Count == unresolved.Count ? "consumer-effect" : "dead-alternative";
					rows.Add(string.Join("\t", "reverse", t, Classify(t, declared, kind), NearestDeclared(t, declared), site));
				}
			}

			foreach (var w in rules.Weapons)
			{
				CheckList("weapon:" + w.Key + ":ValidTargets", w.Value.ValidTargets);
				CheckList("weapon:" + w.Key + ":InvalidTargets", w.Value.InvalidTargets);
				foreach (var wh in w.Value.Warheads.OfType<Warhead>())
				{
					var name = wh.GetType().Name;
					CheckList("weapon:" + w.Key + ":warhead:" + name + ":ValidTargets", wh.ValidTargets);
					CheckList("weapon:" + w.Key + ":warhead:" + name + ":InvalidTargets", wh.InvalidTargets);
				}
			}

			// Forward check: literals in CA/Cameo source, against the same declared set.
			if (sourceRoot != null)
			{
				var literal = new Regex("\"([^\"]*)\"");
				var typed = new Regex("TargetTypes\\.Contains\\(\"([^\"]*)\"\\)");
				foreach (var sub in new[] { "OpenRA.Mods.CA", "OpenRA.Mods.Cameo" })
				{
					var dir = Path.Combine(sourceRoot, sub);
					if (!Directory.Exists(dir))
						continue;
					foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
					{
						var lines = File.ReadAllLines(file);
						for (var i = 0; i < lines.Length; i++)
						{
							var line = lines[i];
							var isTargetLine = line.Contains("BitSet<TargetableType>") || line.Contains("TargetTypes.Contains(");
							if (!isTargetLine)
								continue;
							var found = new List<string>();
							foreach (Match m in typed.Matches(line))
								found.Add(m.Groups[1].Value);
							if (!line.Contains("TargetTypes.Contains("))
								foreach (Match m in literal.Matches(line))
									found.Add(m.Groups[1].Value);
							foreach (var lit in found)
							{
								if (declared.Contains(lit))
									continue;
								var site = Path.GetRelativePath(sourceRoot, file).Replace('\\', '/') + ":" + (i + 1);
								rows.Add(string.Join("\t", "forward", lit, Classify(lit, declared, "forward-fail"),
									NearestDeclared(lit, declared), site));
							}
						}
					}
				}
			}

			// Deterministic output: the header first, then the rows in ordinal order (file and set enumeration order is not stable).
			var sorted = new List<string> { rows[0] };
			sorted.AddRange(rows.Skip(1).OrderBy(r => r, StringComparer.Ordinal));
			File.WriteAllText(outPath, string.Join("\n", sorted) + "\n", new UTF8Encoding(false));
			Console.WriteLine($"target-type lint: {declared.Count} declared, {sorted.Count - 1} problem rows -> {outPath}");
		}

		static string Classify(string token, HashSet<string> declared, string kind)
		{
			if (declared.Contains(token))
				return "resolves";
			var cased = declared.OrderBy(d => d, StringComparer.Ordinal).FirstOrDefault(d => string.Equals(d, token, StringComparison.OrdinalIgnoreCase));
			return cased != null ? "CASE-MISMATCH/" + kind : "UNDECLARED/" + kind;
		}

		static string NearestDeclared(string token, HashSet<string> declared)
		{
			var cased = declared.OrderBy(d => d, StringComparer.Ordinal).FirstOrDefault(d => string.Equals(d, token, StringComparison.OrdinalIgnoreCase));
			if (cased != null)
				return cased;
			var best = "";
			var bestDistance = int.MaxValue;
			foreach (var d in declared.OrderBy(x => x, StringComparer.Ordinal))
			{
				var dist = Levenshtein(token, d);
				if (dist < bestDistance)
				{
					bestDistance = dist;
					best = d;
				}
			}
			return bestDistance <= 2 ? best : "";
		}

		static int Levenshtein(string a, string b)
		{
			var prev = new int[b.Length + 1];
			var cur = new int[b.Length + 1];
			for (var j = 0; j <= b.Length; j++)
				prev[j] = j;
			for (var i = 1; i <= a.Length; i++)
			{
				cur[0] = i;
				for (var j = 1; j <= b.Length; j++)
				{
					var cost = char.ToLowerInvariant(a[i - 1]) == char.ToLowerInvariant(b[j - 1]) ? 0 : 1;
					cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
				}
				(prev, cur) = (cur, prev);
			}
			return prev[b.Length];
		}
	}
}
