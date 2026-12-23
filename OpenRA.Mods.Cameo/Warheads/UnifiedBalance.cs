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
	/// Unit and weapon rows are looked up once, and a weapon's percentage against a unit is worked out once, so a hit
	/// allocates nothing here. Traits are read only from the victim: the shooter may be gone before its shot lands, and
	/// asking a disposed actor for a trait stops the game.
	/// </summary>
	public static class UnifiedBalance
	{
		/// <summary>A victim's armors, read on the first hit the tables cover. Armor traits are fixed when the actor is made;
		/// whether each is on is asked at every hit.</summary>
		static readonly ConditionalWeakTable<Actor, Armor[]> VictimArmors = [];
		static readonly ConditionalWeakTable<WeaponInfo, string> Names = [];
		static readonly WeakReference<World> LastWorld = new(null);
		static UnifiedBalanceTables lastTables;

		static UnifiedBalanceTables TablesOf(Actor victim)
		{
			var world = victim.World;
			if (LastWorld.TryGetTarget(out var last) && ReferenceEquals(last, world))
				return lastTables;

			lastTables = world.WorldActor.TraitOrDefault<UnifiedBalanceTables>();
			LastWorld.SetTarget(world);
			return lastTables;
		}

		public static bool IsOn(Actor victim) => victim != null && TablesOf(victim) != null;

		internal static string NameOf(Actor victim, WeaponInfo weapon)
		{
			if (weapon == null)
				return "";
			if (Names.TryGetValue(weapon, out var name))
				return name;
			foreach (var kv in victim.World.Map.Rules.Weapons)
				Names.AddOrUpdate(kv.Value, kv.Key);
			return Names.TryGetValue(weapon, out name) ? name : "";
		}

		static Armor[] ArmorsOf(Actor victim)
		{
			if (!VictimArmors.TryGetValue(victim, out var armors))
				VictimArmors.AddOrUpdate(victim, armors = victim.TraitsImplementing<Armor>().ToArray());

			return armors;
		}

		/// <summary>The rows of one hit. False when the tables are off or do not list the target, the shooter or the weapon.
		/// Reads no trait of either actor.</summary>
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
			target = data.UnitOf(victim.Info);
			if (target != null)
			{
				shooter = data.UnitOf(firedBy.Info);
				if (shooter != null)
					weapon = data.RowsOf(args?.Weapon, victim)?[shooter.Attacker];
			}

			if (weapon != null)
				return true;

			if (tables.Info.Trace)
				tables.TraceMissing(firedBy, NameOf(victim, args?.Weapon), victim);
			return false;
		}

		static bool ShieldUp(Armor[] armors)
		{
			foreach (var a in armors)
				if (!a.IsTraitDisabled && a.Info.Type == "Shield")
					return true;

			return false;
		}

		/// <summary>What stays of the old armor lookup: the shield's own row while it is up, otherwise only a plating.
		/// False: the hit is not covered by the tables, use the old lookup.</summary>
		public static bool Versus(Actor victim, IReadOnlyDictionary<string, int> versusRows, WarheadArgs args, out int versus)
		{
			versus = 100;
			if (!Find(victim, args?.SourceActor, args, out var tables, out _, out _, out _))
				return false;

			var armors = ArmorsOf(victim);
			if (ShieldUp(armors))
			{
				versus = versusRows.TryGetValue("Shield", out var shield) ? shield : 100;
				return true;
			}

			var platings = tables.Info.Data.Platings;
			foreach (var a in armors)
				if (!a.IsTraitDisabled && a.Info.Type != null && platings.Contains(a.Info.Type) && versusRows.TryGetValue(a.Info.Type, out var v))
					versus = Math.Min(versus, v);

			return true;
		}

		/// <summary>Damage after the layers and the armor number. `damage` holds everything but those (falloff, firepower,
		/// shield row or plating). Returns it unchanged when the tables do not cover the hit. `warhead` is the one that deals it,
		/// `percentageHalf` says whether it is the second application of a warhead that hits twice.</summary>
		public static int Final(Actor victim, Actor firedBy, WarheadArgs args, int damage, object warhead, bool percentageHalf = false)
		{
			if (damage <= 0 || !Find(victim, firedBy, args, out var tables, out var unit, out var shooter, out var weapon))
				return damage;

			// Factors are in millionths.
			var d = (Int128)damage * weapon.Factor * shooter.Factor / 1000000;
			if (ShieldUp(ArmorsOf(victim)))
				return (int)(d / 1000000);

			var v = tables.Info.Data.PercentOf(weapon, unit);
			if (weapon.OverTime)
			{
				var burnt = Layered(d, v, unit.Armor, true, 0, out _);
				if (tables.Info.Trace)
					tables.TraceHit(firedBy, NameOf(victim, args.Weapon), victim, damage, v, 0, burnt);
				return burnt;
			}

			// One impact on one victim takes the fixed part once, however many warheads it has. A second shot takes it again, also
			// when it lands on the same spot in the same tick.
			var key = (victim.ActorID, firedBy.ActorID, args.Weapon, args.ImpactPosition);
			var left = tables.FixedLeft(victim.World.WorldTick, key, warhead, percentageHalf, 10 * unit.Armor);
			var result = Layered(d, v, unit.Armor, false, left, out var next);
			tables.SetFixedLeft(key, next);
			if (tables.Info.Trace)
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

	/// <summary>The tables as read from the mod's file: tab separated rows U (actor), W (weapon), T (layer value), P (plating).
	/// Every name is turned into a number once, so that a hit needs no string.</summary>
	public sealed class UnifiedBalanceTable
	{
		public sealed class UnitRow
		{
			public int Id, Weight, Class, Attacker, Armor;
			public int[] Types;
			public long Factor;
		}

		public sealed class WeaponRow
		{
			public int Id, Damage, Delivery, Attacker;
			public bool OverTime;
			public long Factor;
		}

		const int Missing = int.MinValue;

		public readonly Dictionary<string, UnitRow> Units = [];

		/// <summary>By weapon name; each entry has one row for every attacker class of a shooter that the table lists for it.</summary>
		public readonly Dictionary<string, WeaponRow[]> Weapons = [];
		public readonly HashSet<string> Platings = [];
		public string Checksum { get; private set; }

		readonly Dictionary<ActorInfo, UnitRow> unitsByInfo = [];
		readonly Dictionary<WeaponInfo, WeaponRow[]> weaponsByInfo = [];
		readonly Dictionary<long, long> percents = [];

		// layer values by number: damage type x weight, delivery x unit type, attacker class x class group
		int[,] weightValues, typeValues, classValues;

		/// <summary>The actor type's row, or null.</summary>
		public UnitRow UnitOf(ActorInfo info)
		{
			if (!unitsByInfo.TryGetValue(info, out var unit))
				unitsByInfo[info] = unit = Units.GetValueOrDefault(info.Name);

			return unit;
		}

		/// <summary>The weapon's rows, one per attacker class, or null.</summary>
		public WeaponRow[] RowsOf(WeaponInfo weapon, Actor victim)
		{
			if (weapon == null)
				return null;

			if (!weaponsByInfo.TryGetValue(weapon, out var rows))
				weaponsByInfo[weapon] = rows = Weapons.GetValueOrDefault(UnifiedBalance.NameOf(victim, weapon));

			return rows;
		}

		/// <summary>The layer percentage of a weapon against a unit, in hundredths.</summary>
		public long PercentOf(WeaponRow weapon, UnitRow unit)
		{
			var pair = ((long)weapon.Id << 32) | (uint)unit.Id;
			if (percents.TryGetValue(pair, out var v))
				return v;

			var t1 = Value(typeValues, weapon.Delivery, unit.Types[0]);
			var t2 = unit.Types.Length > 1 ? Value(typeValues, weapon.Delivery, unit.Types[1]) : t1;
			v = UnifiedBalance.Percent(Value(weightValues, weapon.Damage, unit.Weight), t1, t2, Value(classValues, weapon.Attacker, unit.Class));
			percents[pair] = v;
			return v;
		}

		static int Value(int[,] values, int row, int column)
		{
			var v = values[row, column];
			return v != Missing ? v : throw new KeyNotFoundException("The balance table lacks a layer value.");
		}

		static int Number(Dictionary<string, int> numbers, string name)
		{
			if (!numbers.TryGetValue(name, out var number))
				numbers[name] = number = numbers.Count;

			return number;
		}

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

			var read = Convert.ToHexString(SHA1.HashData(bytes))[..8].ToLowerInvariant();
			if (checksum != null && !string.Equals(checksum, read, StringComparison.OrdinalIgnoreCase))
				throw new YamlException($"The balance table {path} has been changed (it reads {read}, the rules name {checksum}), so the game cannot start: reinstall the mod.");

			var table = Parse(Encoding.UTF8.GetString(bytes));
			table.Checksum = read;
			return table;
		}

		/// <summary>The table from its text, lines ending in a line feed only.</summary>
		public static UnifiedBalanceTable Parse(string text)
		{
			var table = new UnifiedBalanceTable();
			Dictionary<string, int> weights = [], types = [], classes = [], attackers = [], damages = [], deliveries = [];
			var weapons = new Dictionary<(string Name, int Shooter), WeaponRow>();
			var values = new Dictionary<(int Layer, int Row, int Column), int>();
			var units = 0;
			var weaponRows = 0;   // every row gets its own number, also one that replaces an earlier row of the same name
			foreach (var line in text.Split('\n'))
			{
				var p = line.Split('\t');
				switch (p[0])
				{
					case "U":
						table.Units[p[1]] = new UnitRow
						{
							Id = units++,
							Weight = Number(weights, p[2]),
							Types = p[3].Split('+').Select(x => Number(types, x)).ToArray(),
							Class = Number(classes, p[4]),
							Armor = Exts.ParseInt32Invariant(p[5]),
							Attacker = Number(attackers, p[6]),
							Factor = Exts.ParseInt64Invariant(p[7])
						};
						break;
					case "W":
						weapons[(p[1], Number(attackers, p[2]))] = new WeaponRow
						{
							Id = weaponRows++,
							Factor = Exts.ParseInt64Invariant(p[3]),
							Damage = Number(damages, p[4]),
							OverTime = p[4] == "Fire" || p[4] == "Chemical",
							Delivery = Number(deliveries, p[5]),
							Attacker = Number(attackers, p[6])
						};
						break;
					case "T":
						var layer = Exts.ParseInt32Invariant(p[1]);
						var row = Number(layer == 0 ? damages : layer == 1 ? deliveries : attackers, p[2]);
						var column = Number(layer == 0 ? weights : layer == 1 ? types : classes, p[3]);
						values[(layer, row, column)] = Exts.ParseInt32Invariant(p[4]);
						break;
					case "P": table.Platings.Add(p[1]); break;
				}
			}

			// every name is known now, so the arrays can be sized
			foreach (var kv in weapons)
			{
				if (!table.Weapons.TryGetValue(kv.Key.Name, out var rows))
					table.Weapons[kv.Key.Name] = rows = new WeaponRow[attackers.Count];

				rows[kv.Key.Shooter] = kv.Value;
			}

			table.weightValues = Fill(damages.Count, weights.Count, values, 0);
			table.typeValues = Fill(deliveries.Count, types.Count, values, 1);
			table.classValues = Fill(attackers.Count, classes.Count, values, 2);
			return table;
		}

		static int[,] Fill(int rows, int columns, Dictionary<(int Layer, int Row, int Column), int> values, int layer)
		{
			var filled = new int[rows, columns];
			for (var r = 0; r < rows; r++)
				for (var c = 0; c < columns; c++)
					filled[r, c] = values.TryGetValue((layer, r, c), out var v) ? v : Missing;

			return filled;
		}
	}
}
