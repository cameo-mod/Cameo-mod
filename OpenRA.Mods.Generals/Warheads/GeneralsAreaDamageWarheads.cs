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
using System.Linq;
using OpenRA.GameRules;
using OpenRA.Mods.Common;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Warheads
{
	// Each Generals actor keeps its old Armor and gains a second one, Gen<StockSet>_<Old>.
	// Upstream's AreaDamage family AVERAGES class armours (AreaDamageWarhead.cs MultiArmorCombination, 277-281), so a Gen row in its Versus would
	// be averaged with the old row. These copies keep the Gen rows in their own table, GenVersus, which the base never sees (its armour selection
	// keeps only types its Versus lists, AreaDamageWarhead.cs 256): the base computes the class row exactly as today, and the Gen row MULTIPLIES
	// it, like a plating. Other games' weapons have no Gen row and skip the second armour, so they hit our units as today.
	// A hit the unified balance tables cover takes its strength from the tables, so there only the Gen rows of 0 (immunities) still act.
	static class GenArmour
	{
		public static int Apply(int classRow, Actor victim, HitShape shape, WarheadArgs args, IReadOnlyDictionary<string, int> genVersus)
		{
			if (genVersus.Count == 0)
				return classRow;

			var gen = victim.TraitsImplementing<Armor>()
				.Where(a => !a.IsTraitDisabled && a.Info.Type != null && genVersus.ContainsKey(a.Info.Type) &&
					(shape.Info.ArmorTypes.IsEmpty || shape.Info.ArmorTypes.Contains(a.Info.Type)))
				.Select(a => genVersus[a.Info.Type]);
			if (UnifiedBalance.Versus(victim, genVersus, args, out _))
				return gen.Contains(0) ? 0 : classRow;

			return Util.ApplyPercentageModifiers(classRow, gen);
		}
	}

	[Desc("AreaDamage with a Generals armour layer: GenVersus rows multiply the upstream class result.")]
	public class GeneralsAreaDamageWarhead : AreaDamageWarhead
	{
		[Desc("Versus per Generals armour type (Gen<StockSet>_<Old>), multiplied on top of the class armour result.")]
		public readonly Dictionary<string, int> GenVersus = new();

		protected override int DamageVersus(Actor victim, HitShape shape, WarheadArgs args)
		{
			return GenArmour.Apply(base.DamageVersus(victim, shape, args), victim, shape, args, GenVersus);
		}
	}

	[Desc("AreaDamagePercentage with a Generals armour layer: GenVersus rows multiply the upstream class result.")]
	public class GeneralsAreaDamagePercentageWarhead : AreaDamagePercentageWarhead
	{
		[Desc("Versus per Generals armour type (Gen<StockSet>_<Old>), multiplied on top of the class armour result.")]
		public readonly Dictionary<string, int> GenVersus = new();

		protected override int DamageVersus(Actor victim, HitShape shape, WarheadArgs args)
		{
			return GenArmour.Apply(base.DamageVersus(victim, shape, args), victim, shape, args, GenVersus);
		}
	}
}
