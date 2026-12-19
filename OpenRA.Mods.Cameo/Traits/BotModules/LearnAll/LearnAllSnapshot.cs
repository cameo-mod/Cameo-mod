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
using System.Globalization;
using System.Linq;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// LEARN-ALL-02 P1b: the accepted snapshot (mods/cameo/ai/learned/learn_all.yaml, schema learn_all_v1). The release reads it once at match start and never
	/// writes it; the DEV fitter (tools/ai/fit_learn_all.py, P1c) is the only writer. Integers only, deterministic order. Layout:
	/// <code>
	/// BotLearnAll:
	///   Version: 1
	///   Applied:                       (DEV bookkeeping: one child per applied game|personality|knob key; the release ignores it)
	///     g1|rush|k:
	///   Knob@rush__wave_role.frontline:   (personality__knob; personality "any" is the global table)
	///     Global: 1041
	///     Own@gdi: 1041
	///     Enemy@nod: 1041
	///     Style@boom: 1041
	/// </code>
	/// A missing file, a foreign root, a missing or non-integer Version or a Version below 1 is UNREADABLE: an empty table (every consumer neutral), and
	/// <see cref="TryParse"/> says so (the loader reports status "error"). A damaged value yields no estimate (dropped, never zero).
	/// LEARN_COUNCIL step 1, the Parse rule (LEARN_COUNCIL_01_DESIGN_02 section 8; versions are additive only, an existing key never changes meaning):
	/// Version 1..<see cref="Version"/> is read as always. A NEWER version is read for every known entry exactly as <see cref="Version"/>; its unknown top-level
	/// entries and unknown knob children are kept as opaque, ordered data (<see cref="LearnTable.Extra"/>, <see cref="LearnKnobAxes.Extra"/>, counted by
	/// <see cref="LearnTable.ExtraCount"/>) so a re-save keeps them. A newer file is never an empty table.
	/// </summary>
	public static class LearnAllSnapshot
	{
		public const string Root = "BotLearnAll";
		public const int Version = 1;
		const string KnobPrefix = "Knob@";
		const string Separator = "__";

		/// <summary>The top-level keys of schema learn_all_v1 besides the Knob@ blocks. LastSeq and Games are the fitter's bookkeeping: known, read by nobody here.</summary>
		static readonly string[] KnownTopLevel = ["Version", "LastSeq", "Games", "Applied"];

		static bool IsKnownTopLevel(string key) => Array.IndexOf(KnownTopLevel, key) >= 0 || key.StartsWith(KnobPrefix, StringComparison.Ordinal);

		static bool IsKnownKnobField(string key) =>
			key == "Global" || key.StartsWith("Own@", StringComparison.Ordinal) || key.StartsWith("Enemy@", StringComparison.Ordinal) || key.StartsWith("Style@", StringComparison.Ordinal);

		/// <summary>The table, or the empty table when the snapshot is unreadable (see <see cref="TryParse"/>).</summary>
		public static LearnTable Parse(IEnumerable<MiniYamlNode> nodes)
		{
			TryParse(nodes, out var table, out _);
			return table;
		}

		/// <summary>
		/// False when the snapshot is unreadable (no <see cref="Root"/> root, a missing or non-integer Version, a Version below 1): <paramref name="table"/> is then the
		/// empty table and <paramref name="reason"/> names the cause. True otherwise, with <paramref name="reason"/> null.
		/// </summary>
		public static bool TryParse(IEnumerable<MiniYamlNode> nodes, out LearnTable table, out string reason)
		{
			table = new LearnTable();
			var root = nodes?.FirstOrDefault(n => n.Key == Root);
			if (root == null)
			{
				reason = "no " + Root + " root";
				return false;
			}

			var version = root.Value.Nodes.FirstOrDefault(n => n.Key == "Version");
			if (version == null)
			{
				reason = "no Version";
				return false;
			}

			if (!int.TryParse(version.Value.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
			{
				reason = "Version is not an integer";
				return false;
			}

			if (v < 1)
			{
				reason = "Version is below 1";
				return false;
			}

			table.ReadVersion(v);
			var newer = v > Version;
			foreach (var node in root.Value.Nodes)
			{
				if (node.Key == "Applied")
				{
					foreach (var applied in node.Value.Nodes)
						table.MarkApplied(applied.Key);
				}
				else if (node.Key.StartsWith(KnobPrefix, StringComparison.Ordinal))
				{
					var key = node.Key[KnobPrefix.Length..];
					var split = key.IndexOf(Separator, StringComparison.Ordinal);
					if (split <= 0 || split + Separator.Length >= key.Length)
						continue;

					var axes = table.Install(key[..split], key[(split + Separator.Length)..]);
					foreach (var child in node.Value.Nodes)
					{
						if (!IsKnownKnobField(child.Key))
						{
							// Version 1: ignored as always. A newer version: kept opaque with its knob (the first of a repeated key wins).
							if (newer && !axes.Extra.ContainsKey(child.Key))
								axes.Extra[child.Key] = child;

							continue;
						}

						if (!int.TryParse(child.Value.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value <= 0)
							continue;

						value = LearnAllMath.ClampStore(value);
						if (child.Key == "Global")
							axes.Global = value;
						else if (child.Key.StartsWith("Own@", StringComparison.Ordinal))
							axes.OwnFaction[child.Key["Own@".Length..]] = value;
						else if (child.Key.StartsWith("Enemy@", StringComparison.Ordinal))
							axes.EnemyFaction[child.Key["Enemy@".Length..]] = value;
						else if (child.Key.StartsWith("Style@", StringComparison.Ordinal))
							axes.Style[child.Key["Style@".Length..]] = value;
					}
				}
				else if (newer && !IsKnownTopLevel(node.Key))
					table.KeepExtra(node.Key, node);
			}

			reason = null;
			return true;
		}

		public static LearnTable ParseText(string text, string name = "learn_all") =>
			Parse(string.IsNullOrWhiteSpace(text) ? null : MiniYaml.FromString(text, name));

		public static bool TryParseText(string text, out LearnTable table, out string reason, string name = "learn_all") =>
			TryParse(string.IsNullOrWhiteSpace(text) ? null : MiniYaml.FromString(text, name), out table, out reason);
	}
}
