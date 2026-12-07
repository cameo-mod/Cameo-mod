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
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// TARGET-PRIO (USER 2026-12-07): radar, communications and tech buildings are high-value. They are found by role,
	/// not by name: a building that carries none of the other target tags (it produces nothing, refines nothing, makes
	/// no power, is not armed, is no yard and holds no support power) and grants a prerequisite that some buildable
	/// actor of the ruleset asks for. Read once per ruleset.
	/// </summary>
	public static class TargetPrioRules
	{
		/// <summary>A prerequisite as written in Buildable: "~name" asks for it without showing it, "!name" asks for its absence (not a requirement).</summary>
		public static string RequiredName(string prerequisite)
		{
			if (string.IsNullOrEmpty(prerequisite) || prerequisite[0] == '!')
				return null;

			return prerequisite[0] == '~' ? prerequisite.Substring(1) : prerequisite;
		}

		/// <summary>The pure rule.</summary>
		public static bool IsTechBuilding(bool isBuilding, bool hasOtherTargetTag, IEnumerable<string> granted, IReadOnlySet<string> required)
		{
			if (!isBuilding || hasOtherTargetTag || granted == null)
				return false;

			foreach (var g in granted)
				if (g != null && required.Contains(g))
					return true;

			return false;
		}

		public static HashSet<string> TechBuildings(Ruleset rules, IReadOnlyDictionary<string, HashSet<string>> tagMap)
		{
			var required = new HashSet<string>(StringComparer.Ordinal);
			foreach (var info in rules.Actors.Values)
				foreach (var buildable in info.TraitInfos<BuildableInfo>())
					foreach (var p in buildable.Prerequisites)
						if (RequiredName(p) is { } name)
							required.Add(name);

			var tech = new HashSet<string>(StringComparer.Ordinal);
			foreach (var kv in rules.Actors)
			{
				if (kv.Key.StartsWith('^'))
					continue;

				var granted = new List<string>();
				foreach (var t in kv.Value.TraitInfos<ITechTreePrerequisiteInfo>())
					granted.AddRange(t.Prerequisites(kv.Value));

				if (IsTechBuilding(kv.Value.HasTraitInfo<BuildingInfo>(), tagMap.ContainsKey(kv.Key), granted, required))
					tech.Add(kv.Key);
			}

			return tech;
		}
	}
}
