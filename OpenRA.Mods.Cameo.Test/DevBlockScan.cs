#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// T24 H2 part B: a text scan of the `#if CAMEO_DEV_LOGGING` blocks. Inside such a block a call may only log. A call whose
	/// name says it orders, claims, releases, grants, leases, requests or draws (Random, Rng) is a finding. The scan is a
	/// ratchet, not a proof: it cannot see an assignment with a side effect, a call with a harmless name, or a DEV-only symbol
	/// that leaks into Release (the Release compile in the gate catches that direction). Known hits are listed by the test.
	/// </summary>
	public static class DevBlockScan
	{
		static readonly Regex CallName = new(@"(\w+)\s*\(", RegexOptions.CultureInvariant);
		static readonly Regex Forbidden = new("Request|Order|Claim|Release|Grant|Lend|Lease|Random|Rng|Draw|Assign", RegexOptions.CultureInvariant);
		static readonly Regex Allowed = new("Log|Row|Write|Append|Describe|Record|Dump|Dev|Ledger|Emit|Format|OrderBy|ThenBy", RegexOptions.CultureInvariant);

		/// <summary>The forbidden calls inside DEV blocks of one source text, as (1-based line, method name).</summary>
		public static IReadOnlyList<(int Line, string Name)> ForbiddenCalls(string source)
		{
			ArgumentNullException.ThrowIfNull(source);

			var hits = new List<(int Line, string Name)>();
			var lines = source.Replace("\r\n", "\n").Split('\n');
			var inBlock = false;
			var depth = 0;
			for (var i = 0; i < lines.Length; i++)
			{
				var s = lines[i].Trim();
				if (!inBlock)
				{
					if (s.StartsWith("#if CAMEO_DEV_LOGGING", StringComparison.Ordinal))
					{
						inBlock = true;
						depth = 0;
					}

					continue;
				}

				if (s.StartsWith("#if", StringComparison.Ordinal))
				{
					depth++;
					continue;
				}

				if (s.StartsWith("#endif", StringComparison.Ordinal))
				{
					if (depth == 0)
						inBlock = false;
					else
						depth--;

					continue;
				}

				if (s.StartsWith("#else", StringComparison.Ordinal) && depth == 0)
				{
					inBlock = false;
					continue;
				}

				if (s.StartsWith("//", StringComparison.Ordinal))
					continue;

				foreach (Match call in CallName.Matches(lines[i]))
				{
					var name = call.Groups[1].Value;
					if (Forbidden.IsMatch(name) && !Allowed.IsMatch(name))
						hits.Add((i + 1, name));
				}
			}

			return hits;
		}
	}
}
