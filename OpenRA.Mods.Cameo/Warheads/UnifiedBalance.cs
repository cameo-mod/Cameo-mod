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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using OpenRA.GameRules;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Warheads
{
	/// <summary>A warhead whose covered hits the tables work out: what such a hit starts from, on a type of actor.</summary>
	public interface IUnifiedWarhead
	{
		/// <summary>The warhead's own damage, or its share of the type's health.</summary>
		int RawDamage(ActorInfo victim);

		/// <summary>What it deals a second time in the same hit, 0 for most.</summary>
		int SecondDamage(ActorInfo victim);
	}

	/// <summary>A later ring of an impact on a victim an earlier ring reached: the fixed reduction was paid then.</summary>
	public sealed class LaterRingArgs : WarheadArgs
	{
		public LaterRingArgs(WarheadArgs args)
			: base(args) { }
	}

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
		static readonly ConditionalWeakTable<Ruleset, RuleBook> Books = [];
		const long Whole = 1000000;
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
			if (Immune(armors, versusRows))
			{
				versus = 0;
				return true;
			}

			if (ShieldUp(armors))
			{
				versus = versusRows.TryGetValue("Shield", out var shield) ? shield : 100;
				return true;
			}

			versus = PlatingOf(tables.Info.Data, armors, versusRows);
			return true;
		}

		/// <summary>A row of 0 for an armor that is on is immunity, and stays one under the tables.</summary>
		static bool Immune(Armor[] armors, IReadOnlyDictionary<string, int> versusRows)
		{
			foreach (var a in armors)
				if (!a.IsTraitDisabled && a.Info.Type != null && versusRows.TryGetValue(a.Info.Type, out var v) && v == 0)
					return true;

			return false;
		}

		/// <summary>The lowest row of the platings that are on, 100 when there is none or it is above 100.</summary>
		static int PlatingOf(UnifiedBalanceTable data, Armor[] armors, IReadOnlyDictionary<string, int> versusRows)
		{
			var versus = 100;
			foreach (var a in armors)
				if (!a.IsTraitDisabled && a.Info.Type != null && data.Platings.Contains(a.Info.Type) && versusRows.TryGetValue(a.Info.Type, out var v))
					versus = Math.Min(versus, v);

			return versus;
		}

		/// <summary>What one impact of a weapon does to a fresh unit of a type, for bots and other readers: the damage of every
		/// warhead that may hit the type, after both factors, the layers and the armor number, as a direct hit without falloff,
		/// firepower, shield or plating. Without a shooter the weapon's rows for the attacker classes count alike and the
		/// shooter's factor counts as 1. Reads actor types only, so any thread may ask, and each answer is kept. False: these
		/// rules have no tables, or the tables do not cover the three.</summary>
		public static bool TryWorth(Ruleset rules, ActorInfo shooter, WeaponInfo weapon, ActorInfo victim, out int damage)
		{
			damage = 0;
			var data = rules.Actors.TryGetValue("world", out var world) ? world.TraitInfoOrDefault<UnifiedBalanceTablesInfo>()?.Data : null;
			if (data == null || !data.Units.TryGetValue(victim.Name, out var target))
				return false;

			var book = Books.GetValue(rules, r => new RuleBook(r));
			if (!book.Names.TryGetValue(weapon, out var name) || !data.Weapons.TryGetValue(name, out var rows))
				return false;

			UnifiedBalanceTable.UnitRow firedBy = null;
			if (shooter != null && (!data.Units.TryGetValue(shooter.Name, out firedBy) || rows[firedBy.Attacker] == null))
				return false;

			if (book.Worth.TryGetValue((shooter, weapon, victim), out damage))
				return true;

			var types = default(BitSet<TargetableType>);
			foreach (var targetable in victim.TraitInfos<TargetableInfo>())
				if (targetable.EnabledByDefault)
					types = types.Union(targetable.TargetTypes);

			if (!weapon.ValidTargets.Overlaps(types) || weapon.InvalidTargets.Overlaps(types))
			{
				book.Worth[(shooter, weapon, victim)] = 0;
				return true;
			}

			// warheads with one delay are one impact and share the fixed reduction
			var impacts = weapon.Warheads.OfType<DamageWarhead>()
				.Where(w => w.Damage > 0 && w is IUnifiedWarhead && w.ValidRelationships.HasRelationship(PlayerRelationship.Enemy)
					&& w.ValidTargets.Overlaps(types) && !w.InvalidTargets.Overlaps(types))
				.GroupBy(w => w.Delay, w => (IUnifiedWarhead)w)
				.ToArray();

			var mine = firedBy != null ? [rows[firedBy.Attacker]] : rows.Where(r => r != null).ToArray();
			var shooterFactor = firedBy?.Factor ?? Whole;
			long sum = 0;
			foreach (var row in mine)
			{
				var percent = data.LayerPercent(row, target);
				foreach (var impact in impacts)
				{
					var left = 10 * target.Armor;
					foreach (var hit in impact)
					{
						sum += Apply(row, shooterFactor, target, hit.RawDamage(victim), percent, ref left);
						sum += Apply(row, shooterFactor, target, hit.SecondDamage(victim), percent, ref left);
					}
				}
			}

			book.Worth[(shooter, weapon, victim)] = damage = (int)(sum / mine.Length);
			return true;
		}

		/// <summary>For automatic target choice: what a covered hit of this warhead does to the victim now, in percent of the
		/// warhead's damage. The engine asks without a shooter, so the shooter's factor counts as 1 and the weapon's rows for
		/// the attacker classes count alike. False: the tables do not cover the pair, and the warhead's own rows decide.</summary>
		public static bool TargetingScore(Actor victim, DamageWarhead warhead, IReadOnlyDictionary<string, int> versusRows, out WeaponTargetScore score)
		{
			score = default;
			if (victim?.World.WorldActor == null)
				return false;

			var tables = TablesOf(victim);
			if (tables == null)
				return false;

			var data = tables.Info.Data;
			var target = data.UnitOf(victim.Info);
			if (target == null)
				return false;

			var book = Books.GetValue(victim.World.Map.Rules, r => new RuleBook(r));
			if (!book.Warheads.TryGetValue(warhead, out var use) || !data.Weapons.TryGetValue(use.Weapon, out var rows))
				return false;

			var armors = ArmorsOf(victim);
			if (Immune(armors, versusRows))
			{
				score = new WeaponTargetScore(0, 1);
				return true;
			}

			var shield = ShieldUp(armors);
			var old = shield ? versusRows.GetValueOrDefault("Shield", 100) : PlatingOf(data, armors, versusRows);
			if (warhead is not IUnifiedWarhead hit)
			{
				// integrity damage reads nothing but the shield row or a plating
				score = new WeaponTargetScore(old, 1);
				return true;
			}

			var raw = hit.RawDamage(victim.Info);
			long count = 0, factors = 0, sum = 0;
			foreach (var row in rows)
			{
				if (row == null)
					continue;

				count++;
				factors += row.Factor;
				if (shield)
					continue;

				// the warheads before this one in the impact take their part of the fixed reduction first, as in a hit
				var percent = data.PercentOf(row, target);
				var left = 10 * target.Armor;
				foreach (var earlier in use.Before)
				{
					Apply(row, Whole, target, (long)earlier.RawDamage(victim.Info) * old / 100, percent, ref left);
					Apply(row, Whole, target, (long)earlier.SecondDamage(victim.Info) * old / 100, percent, ref left);
				}

				sum += Apply(row, Whole, target, (long)raw * old / 100, percent, ref left);
			}

			if (shield)
				score = new WeaponTargetScore((BigInteger)old * factors, (BigInteger)count * Whole);
			else if (raw <= 0)
				score = new WeaponTargetScore(0, 1);
			else
				score = new WeaponTargetScore((BigInteger)sum * 100, (BigInteger)raw * count);

			return true;
		}

		/// <summary>One application of damage with one weapon row, after what came before it took of the fixed reduction.</summary>
		static int Apply(UnifiedBalanceTable.WeaponRow row, long shooterFactor, UnifiedBalanceTable.UnitRow target, long damage, long percent, ref int left)
		{
			if (damage <= 0)
				return 0;

			var d = (Int128)damage * row.Factor * shooterFactor / Whole;
			var result = Layered(d, percent, target.Armor, row.OverTime, left, out var next);
			left = next;
			return result;
		}

		/// <summary>What one ruleset's weapons are to the tables, worked out once.</summary>
		sealed class RuleBook
		{
			public readonly Dictionary<WeaponInfo, string> Names = [];
			public readonly ConcurrentDictionary<(ActorInfo Shooter, WeaponInfo Weapon, ActorInfo Victim), int> Worth = new();

			/// <summary>Each damaging warhead's weapon, and the warheads before it that land with it on the same targets.</summary>
			public readonly Dictionary<DamageWarhead, (string Weapon, IUnifiedWarhead[] Before)> Warheads = [];

			public RuleBook(Ruleset rules)
			{
				foreach (var kv in rules.Weapons)
				{
					Names[kv.Value] = kv.Key;
					var damaging = kv.Value.Warheads.OfType<DamageWarhead>().Where(w => w.Damage > 0).ToArray();
					for (var i = 0; i < damaging.Length; i++)
					{
						var warhead = damaging[i];
						var before = damaging.Take(i).Where(o => o.Delay == warhead.Delay && o.ValidTargets.Overlaps(warhead.ValidTargets)
							&& o.ValidRelationships.HasRelationship(PlayerRelationship.Enemy) == warhead.ValidRelationships.HasRelationship(PlayerRelationship.Enemy));
						Warheads[warhead] = (kv.Key, before.OfType<IUnifiedWarhead>().ToArray());
					}
				}
			}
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

			if (args is LaterRingArgs)
				return Layered(d, v, unit.Armor, false, 0, out _);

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
			if (!percents.TryGetValue(pair, out var v))
				percents[pair] = v = LayerPercent(weapon, unit);

			return v;
		}

		/// <summary>The same, worked out each time: reads only what Parse made, so any thread may ask.</summary>
		public long LayerPercent(WeaponRow weapon, UnitRow unit)
		{
			var t1 = Value(typeValues, weapon.Delivery, unit.Types[0]);
			var t2 = unit.Types.Length > 1 ? Value(typeValues, weapon.Delivery, unit.Types[1]) : t1;
			return UnifiedBalance.Percent(Value(weightValues, weapon.Damage, unit.Weight), t1, t2, Value(classValues, weapon.Attacker, unit.Class));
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
