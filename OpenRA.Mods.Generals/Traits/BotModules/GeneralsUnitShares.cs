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

using System.Collections.Generic;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("The UnitsToBuild shares of one Zero Hour general. GeneralsUnitBuilderBotModule reads the enabled copy of this trait on the player actor:",
		"its entries replace the module's own share for the same unit name, names it does not list keep the module's value. With no copy enabled the module uses its own UnitsToBuild as before.",
		"Put RequiresCondition on each copy so that exactly one is enabled for a bot.")]
	public class GeneralsUnitSharesInfo : ConditionalTraitInfo
	{
		[Desc("Share (percent of all positionable actors the bot owns) per unit type; the bot builds a type only while its count is below this share of what it owns. 0 stops the type.")]
		public readonly Dictionary<string, int> UnitsToBuild = new Dictionary<string, int>();

		public override object Create(ActorInitializer init) { return new GeneralsUnitShares(this); }
	}

	public class GeneralsUnitShares : ConditionalTrait<GeneralsUnitSharesInfo>
	{
		Dictionary<string, int> merged;
		Dictionary<string, int> mergedFrom;

		public GeneralsUnitShares(GeneralsUnitSharesInfo info)
			: base(info) { }

		/// <summary>The module's table with this trait's entries replacing the values of the same names (cached per base table).</summary>
		public Dictionary<string, int> Table(Dictionary<string, int> baseTable)
		{
			if (merged != null && ReferenceEquals(mergedFrom, baseTable))
				return merged;

			var table = baseTable == null ? new Dictionary<string, int>() : new Dictionary<string, int>(baseTable);
			foreach (var kv in Info.UnitsToBuild)
				table[kv.Key] = kv.Value;

			merged = table;
			mergedFrom = baseTable;
			return table;
		}

		/// <summary>The table the module uses: the one enabled copy's merged table; with none or more than one enabled, the module's own table (enabled says how many were enabled, the caller logs more than one).</summary>
		public static Dictionary<string, int> Select(IEnumerable<GeneralsUnitShares> traits, Dictionary<string, int> baseTable, out int enabled)
		{
			GeneralsUnitShares only = null;
			enabled = 0;
			foreach (var s in traits)
			{
				if (s.IsTraitDisabled)
					continue;

				enabled++;
				only = s;
			}

			return enabled == 1 ? only.Table(baseTable) : baseTable;
		}

		/// <summary>The stock share test of UnitBuilderBotModuleCA.ChooseUnitToBuild: count * 100 &lt; share * total.</summary>
		public static bool PassesShare(int owned, int total, int share)
		{
			return owned * 100 < share * total;
		}
	}
}
