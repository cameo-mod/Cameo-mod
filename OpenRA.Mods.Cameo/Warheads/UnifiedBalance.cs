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
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using OpenRA.GameRules;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Warheads
{
	/// <summary>
	/// The unified balance damage rules. They act only in a world whose world actor has the UnifiedBalanceTables trait.
	/// Damage = the warhead's damage (with firepower, falloff and the shield row or plating) x weapon factor x shooter factor
	/// x the layer percentage, divided by (100 + armor) / 100. One impact also loses a fixed 10 x armor, down to a floor of
	/// a tenth. Fire and Chemical damage take the percentage reduction only. All arithmetic is in whole numbers.
	/// </summary>
	public static class UnifiedBalance
	{
		static readonly ConditionalWeakTable<WeaponInfo, string> Names = [];

		static UnifiedBalanceTables TablesOf(Actor victim) => victim.World.WorldActor.TraitOrDefault<UnifiedBalanceTables>();

		public static bool IsOn(Actor victim) => victim != null && TablesOf(victim) != null;

		static string NameOf(Actor victim, WeaponInfo weapon)
		{
			if (weapon == null)
				return "";
			if (Names.TryGetValue(weapon, out var name))
				return name;
			foreach (var kv in victim.World.Map.Rules.Weapons)
				Names.AddOrUpdate(kv.Value, kv.Key);
			return Names.TryGetValue(weapon, out name) ? name : "";
		}

		/// <summary>The rows of one hit. False when the tables are off or do not list the target, the shooter or the weapon.</summary>
		static bool Find(Actor victim, Actor firedBy, WarheadArgs args, out UnifiedBalanceTables tables,
			out UnifiedBalanceTable.UnitRow target, out UnifiedBalanceTable.UnitRow shooter, out UnifiedBalanceTable.WeaponRow weapon)
		{
			tables = null;
			target = shooter = null;
			weapon = null;
			if (victim == null || firedBy == null)
				return false;

			tables = TablesOf(victim);
			if (tables == null)
				return false;

			var data = tables.Info.Data;
			if (data.Units.TryGetValue(victim.Info.Name, out target) && data.Units.TryGetValue(firedBy.Info.Name, out shooter)
				&& data.Weapons.TryGetValue(NameOf(victim, args?.Weapon) + "|" + shooter.Attacker, out weapon))
				return true;

			tables.TraceMissing(firedBy, NameOf(victim, args?.Weapon), victim);
			return false;
		}

		static bool ShieldUp(Actor victim) => victim.TraitsImplementing<Armor>().Any(a => !a.IsTraitDisabled && a.Info.Type == "Shield");

		/// <summary>What stays of the old armor lookup: the shield's own row while it is up, otherwise only a plating.
		/// False: the hit is not covered by the tables, use the old lookup.</summary>
		public static bool Versus(Actor victim, IReadOnlyDictionary<string, int> versusRows, WarheadArgs args, out int versus)
		{
			versus = 100;
			if (!Find(victim, args?.SourceActor, args, out var tables, out _, out _, out _))
				return false;

			if (ShieldUp(victim))
			{
				versus = versusRows.TryGetValue("Shield", out var shield) ? shield : 100;
				return true;
			}

			var platings = tables.Info.Data.Platings;
			foreach (var a in victim.TraitsImplementing<Armor>())
				if (!a.IsTraitDisabled && a.Info.Type != null && platings.Contains(a.Info.Type) && versusRows.TryGetValue(a.Info.Type, out var v))
					versus = Math.Min(versus, v);

			return true;
		}

		/// <summary>Damage after the layers and the armor number. `damage` holds everything but those (falloff, firepower,
		/// shield row or plating). Returns it unchanged when the tables do not cover the hit.</summary>
		public static int Final(Actor victim, Actor firedBy, WarheadArgs args, int damage)
		{
			if (damage <= 0 || !Find(victim, firedBy, args, out var tables, out var target, out var shooter, out var weapon))
				return damage;

			// Factors are in millionths.
			var d = (Int128)damage * weapon.Factor * shooter.Factor / 1000000;
			if (ShieldUp(victim))
				return (int)(d / 1000000);

			var values = tables.Info.Data.Values;
			var t1 = values[1][weapon.Delivery + "|" + target.Types[0]];
			var t2 = target.Types.Length > 1 ? values[1][weapon.Delivery + "|" + target.Types[1]] : t1;
			var v = Percent(values[0][weapon.Damage + "|" + target.Weight], t1, t2, values[2][weapon.Attacker + "|" + target.Class]);
			if (weapon.Damage == "Fire" || weapon.Damage == "Chemical")
			{
				var burnt = Layered(d, v, target.Armor, true, 0, out _);
				tables.TraceHit(firedBy, NameOf(victim, args.Weapon), victim, damage, v, 0, burnt);
				return burnt;
			}

			// One impact on one victim takes the fixed part once, however many warheads it has.
			var key = (victim.ActorID, firedBy.ActorID, args.Weapon, args.ImpactPosition);
			var left = tables.FixedLeft(victim.World.WorldTick, key, 10 * target.Armor);
			var result = Layered(d, v, target.Armor, false, left, out var next);
			tables.SetFixedLeft(key, next);
			tables.TraceHit(firedBy, NameOf(victim, args.Weapon), victim, damage, v, left, result);
			return result;
		}

		/// <summary>Cube root of W x T x C, where T is the geometric mean of one or two unit types: a sixth root of whole numbers,
		/// rounded once to the nearest whole percent; returned in hundredths.</summary>
		public static long Percent(int w, int t1, int t2, int c)
		{
			var product = (Int128)w * w * t1 * t2 * c * c;
			long lo = 0, hi = 1000;
			while (lo < hi)
			{
				var mid = (lo + hi + 1) / 2;
				if ((Int128)mid * mid * mid * mid * mid * mid <= product)
					lo = mid;
				else
					hi = mid - 1;
			}

			var up = 2 * lo + 1;
			return ((Int128)up * up * up * up * up * up <= 64 * product ? lo + 1 : lo) * 100;
		}

		/// <summary>One hit: d is the damage times both factors, in millionths; v the layer percentage in hundredths;
		/// left what is still to be taken off by the fixed part.</summary>
		public static int Layered(Int128 d, long v, int armor, bool overtime, int left, out int stillLeft)
		{
			var d1 = (long)(d * v / 10000 / 1000000);
			var d2 = d1 * 100 / (100 + armor);
			if (overtime)
			{
				stillLeft = 0;
				return (int)Math.Max(1, d2);
			}

			var result = Math.Max(Math.Max(1, d1 / 10), d2 - left);
			stillLeft = (int)Math.Max(0, left - (d2 - result));
			return (int)result;
		}
	}

	/// <summary>The tables as read from the mod's file: tab separated rows U (actor), W (weapon), T (layer value), P (plating).</summary>
	public sealed class UnifiedBalanceTable
	{
		public sealed class UnitRow { public string Weight, Class, Attacker; public string[] Types; public int Armor; public long Factor; }
		public sealed class WeaponRow { public long Factor; public string Damage, Delivery, Attacker; }

		public readonly Dictionary<string, UnitRow> Units = [];
		public readonly Dictionary<string, WeaponRow> Weapons = [];
		public readonly Dictionary<string, int>[] Values = [[], [], []];
		public readonly HashSet<string> Platings = [];
		public string Checksum { get; private set; }

		/// <summary>Throws, with one plain sentence, when the file is missing or is not the one the rules name.</summary>
		public static UnifiedBalanceTable Load(string path, string checksum)
		{
			if (!Game.ModData.DefaultFileSystem.TryOpen(path, out var stream))
				throw new YamlException($"The balance table {path} is missing, so the game cannot start: reinstall the mod.");

			byte[] bytes;
			using (stream)
			{
				var buffer = new MemoryStream();
				stream.CopyTo(buffer);
				bytes = buffer.ToArray().Where(x => x != (byte)'\r').ToArray();
			}

			var table = new UnifiedBalanceTable { Checksum = Convert.ToHexString(SHA1.HashData(bytes))[..8].ToLowerInvariant() };
			if (checksum != null && !string.Equals(checksum, table.Checksum, StringComparison.OrdinalIgnoreCase))
				throw new YamlException($"The balance table {path} has been changed (it reads {table.Checksum}, the rules name {checksum}), so the game cannot start: reinstall the mod.");

			foreach (var line in Encoding.UTF8.GetString(bytes).Split('\n'))
			{
				var p = line.Split('\t');
				switch (p[0])
				{
					case "U": table.Units[p[1]] = new UnitRow { Weight = p[2], Types = p[3].Split('+'), Class = p[4], Armor = Exts.ParseInt32Invariant(p[5]), Attacker = p[6], Factor = Exts.ParseInt64Invariant(p[7]) }; break;
					case "W": table.Weapons[p[1] + "|" + p[2]] = new WeaponRow { Factor = Exts.ParseInt64Invariant(p[3]), Damage = p[4], Delivery = p[5], Attacker = p[6] }; break;
					case "T": table.Values[Exts.ParseInt32Invariant(p[1])][p[2] + "|" + p[3]] = Exts.ParseInt32Invariant(p[4]); break;
					case "P": table.Platings.Add(p[1]); break;
				}
			}

			return table;
		}
	}
}
