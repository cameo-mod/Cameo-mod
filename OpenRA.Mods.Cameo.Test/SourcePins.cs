/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
// TESTPIN-01: source-pinned tests read the repository's own source, never the shared build copy under
// <engine>\bin\source. That copy is build output written by whichever worktree built last, so pins read it
// and could disagree between worktrees on the same engine.
//
// A logical path such as "mods/Cameo/Traits/X.cs" is mapped to its repo file through this project's own
// <None Include=... Link="source/..."> items (exact items and wildcard items with a %(RecursiveDir) link).
// There is no fallback to the build copy: an unmapped path throws.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace OpenRA.Mods.Cameo.Test
{
	static class SourcePins
	{
		const string LinkRoot = "source/";

		static readonly Lazy<List<(string Link, string Include)>> Items = new(LoadItems);
		static readonly Lazy<string> ProjectDirectory = new(() => Path.GetDirectoryName(ThisFile()));

		// The repo root is the parent of this test project's directory.
		public static string Repo(params string[] parts) =>
			Path.GetFullPath(Path.Combine(new[] { Path.GetDirectoryName(ProjectDirectory.Value) }.Concat(parts).ToArray()));

		// The repo file behind a logical source path. Throws when no link maps it.
		public static string Resolve(params string[] parts)
		{
			var logical = string.Join("/", parts);
			foreach (var (link, include) in Items.Value)
			{
				var star = include.IndexOf('*');
				if (star < 0)
				{
					if (string.Equals(link, LinkRoot + logical, StringComparison.OrdinalIgnoreCase))
					{
						var exact = Path.GetFullPath(Path.Combine(ProjectDirectory.Value, include));
						if (File.Exists(exact))
							return exact;
					}

					continue;
				}

				var percent = link.IndexOf('%');
				var linkPrefix = percent < 0 ? link : link.Substring(0, percent);
				if (!linkPrefix.StartsWith(LinkRoot, StringComparison.OrdinalIgnoreCase))
					continue;

				var relative = linkPrefix.Substring(LinkRoot.Length);
				if (!logical.StartsWith(relative, StringComparison.OrdinalIgnoreCase))
					continue;

				var rest = logical.Substring(relative.Length);
				var baseDirectory = include.Substring(0, star);
				var candidate = Path.GetFullPath(Path.Combine(ProjectDirectory.Value, baseDirectory, rest));
				if (File.Exists(candidate))
					return candidate;
			}

			throw new FileNotFoundException("no repo source is linked for the pinned path '" + logical + "' in " + ProjectFile());
		}

		public static string Read(params string[] parts) => File.ReadAllText(Resolve(parts));

		// The repo files that the link items put under a logical directory, the same set the build copy used to hold.
		// Non-recursive returns direct members only; recursive includes nested ones. Files under obj or bin are skipped.
		public static string[] Files(string logicalDirectory, string pattern, bool recursive)
		{
			var dir = logicalDirectory.Trim('/');
			var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
			var results = new List<string>();
			foreach (var (link, include) in Items.Value)
			{
				var linkRelative = link.Substring(LinkRoot.Length);
				var star = include.IndexOf('*');
				if (star < 0)
				{
					var file = Path.GetFullPath(Path.Combine(ProjectDirectory.Value, include));
					var parent = (Path.GetDirectoryName(linkRelative) ?? "").Replace('\\', '/');
					var inside = recursive
						? (parent + "/").StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase)
						: string.Equals(parent, dir, StringComparison.OrdinalIgnoreCase);
					if (inside && File.Exists(file) && Like(Path.GetFileName(file), pattern))
						results.Add(file);
					continue;
				}

				var percent = linkRelative.IndexOf('%');
				var linkPrefix = (percent < 0 ? linkRelative : linkRelative.Substring(0, percent)).TrimEnd('/');
				var includeBase = include.Substring(0, star);
				if (string.Equals(dir, linkPrefix, StringComparison.OrdinalIgnoreCase)
					|| dir.StartsWith(linkPrefix + "/", StringComparison.OrdinalIgnoreCase))
				{
					var rest = dir.Substring(linkPrefix.Length).Trim('/');
					var root = Path.GetFullPath(Path.Combine(ProjectDirectory.Value, includeBase, rest));
					if (Directory.Exists(root))
						results.AddRange(Directory.GetFiles(root, pattern, option)
							.Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar)
								.Any(s => s.Equals("obj", StringComparison.OrdinalIgnoreCase) || s.Equals("bin", StringComparison.OrdinalIgnoreCase))));
				}
				else if (recursive && linkPrefix.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase))
				{
					var root = Path.GetFullPath(Path.Combine(ProjectDirectory.Value, includeBase));
					if (Directory.Exists(root))
						results.AddRange(Directory.GetFiles(root, pattern, option)
							.Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar)
								.Any(s => s.Equals("obj", StringComparison.OrdinalIgnoreCase) || s.Equals("bin", StringComparison.OrdinalIgnoreCase))));
				}
			}

			return results.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
		}

		static bool Like(string name, string pattern) =>
			Regex.IsMatch(name, "^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$", RegexOptions.IgnoreCase);

		static List<(string Link, string Include)> LoadItems()
		{
			var document = XDocument.Load(ProjectFile());
			return document.Descendants()
				.Where(e => e.Attribute("Link") != null && e.Attribute("Include") != null
					&& e.Attribute("Link").Value.StartsWith(LinkRoot, StringComparison.OrdinalIgnoreCase))
				.Select(e => (e.Attribute("Link").Value, e.Attribute("Include").Value))
				.ToList();
		}

		static string ProjectFile() => Path.Combine(ProjectDirectory.Value, "OpenRA.Mods.Cameo.Test.csproj");

		static string ThisFile([CallerFilePath] string path = "") => path;
	}
}
