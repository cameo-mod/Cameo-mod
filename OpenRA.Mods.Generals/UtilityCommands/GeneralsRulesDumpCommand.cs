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
using System.IO;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.UtilityCommands
{
	// The engine's own view of the Generals rules. For every Generals actor (usa_, china_, gla_) the loaded
	// trait infos sorted by class and instance, each with its class, the assembly the class came from and its saved field values; then every
	// weapon with its warhead classes and their assemblies. Run before and after a code move; the values must not change, only the assembly
	// of a moved class may.
	public class GeneralsRulesDumpCommand : IUtilityCommand
	{
		string IUtilityCommand.Name => "--generals-rules-dump";

		// One line per value, every collection written out: FieldSaver prints "(Collection)" for the collection types it has no case for.
		// Lists keep their order; sets and dictionaries are sorted so two runs give the same text; an object FieldSaver cannot format is written field by field.
		public static string Format(object v, int depth)
		{
			if (v == null)
				return "";
			if (v is string s)
				return s;
			if (v is IDictionary d)
			{
				var items = new List<string>();
				foreach (DictionaryEntry e in d)
					items.Add(Format(e.Key, depth + 1) + "=" + Format(e.Value, depth + 1));
				items.Sort(StringComparer.Ordinal);
				return "{" + string.Join(", ", items) + "}";
			}

			if (v is IEnumerable en)
			{
				var items = en.Cast<object>().Select(x => Format(x, depth + 1)).ToList();
				var ordered = v is IList || v.GetType().IsArray || (v.GetType().IsGenericType && v.GetType().GetGenericTypeDefinition().Name.StartsWith("ImmutableArray", StringComparison.Ordinal));
				if (!ordered)
					items.Sort(StringComparer.Ordinal);
				return "[" + string.Join(", ", items) + "]";
			}

			var text = FieldSaver.FormatValue(v);
			var type = v.GetType();
			if (depth < 3 && !type.IsPrimitive && !type.IsEnum && (text == type.ToString() || text == "(Collection)"))
				return "{" + string.Join(", ", type.GetFields(BindingFlags.Public | BindingFlags.Instance).OrderBy(f => f.Name, StringComparer.Ordinal)
					.Select(f => f.Name + ": " + Format(f.GetValue(v), depth + 1))) + "}";
			return text;
		}

		static void WriteFields(StreamWriter w, object o, string indent, Func<FieldInfo, bool> keep)
		{
			foreach (var f in o.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance).Where(keep).OrderBy(f => f.Name, StringComparer.Ordinal))
			{
				string value;
				try
				{
					value = Format(f.GetValue(o), 0);
				}
				catch (Exception e)
				{
					value = "unreadable: " + e.GetType().Name;
				}

				w.WriteLine(indent + f.Name + ": " + value);
			}
		}

		bool IUtilityCommand.ValidateArguments(string[] args) { return args.Length == 2; }

		[Desc("OUTFILE", "Write every Generals actor's loaded traits (class, assembly, field values) and every weapon's warhead classes.")]
		void IUtilityCommand.Run(Utility utility, string[] args)
		{
			var modData = Game.ModData = utility.ModData;
			var rules = modData.DefaultRules;
			// an absolute path, its folder made first: a relative one would be taken from engine/bin
			var outPath = Path.GetFullPath(args[1]);
			Directory.CreateDirectory(Path.GetDirectoryName(outPath));
			using var w = new StreamWriter(outPath);
			var actors = rules.Actors.Values.Where(a => a.Name.StartsWith("usa_", StringComparison.Ordinal)
				|| a.Name.StartsWith("china_", StringComparison.Ordinal) || a.Name.StartsWith("gla_", StringComparison.Ordinal)).OrderBy(a => a.Name, StringComparer.Ordinal);
			foreach (var a in actors)
			{
				w.WriteLine(a.Name + ":");
				foreach (var t in a.TraitInfos<TraitInfo>().OrderBy(t => t.GetType().Name, StringComparer.Ordinal).ThenBy(t => t.InstanceName ?? "", StringComparer.Ordinal))
				{
					var type = t.GetType();
					w.WriteLine("\t" + type.Name + (t.InstanceName != null ? "@" + t.InstanceName : "") + " [" + type.Assembly.GetName().Name + "]");
					foreach (var f in type.GetFields(BindingFlags.Public | BindingFlags.Instance).OrderBy(f => f.Name, StringComparer.Ordinal))
					{
						string value;
						try
						{
							value = Format(f.GetValue(t), 0);
						}
						catch (Exception e)
						{
							value = "unreadable: " + e.GetType().Name;
						}

						w.WriteLine("		" + f.Name + ": " + value);
					}
				}
			}

			// Every weapon with its own fields and each warhead's class, assembly and
			// fields, so a move that changes a value shows in the diff.
			w.WriteLine("Weapons:");
			foreach (var kv in rules.Weapons.OrderBy(k => k.Key, StringComparer.Ordinal))
			{
				w.WriteLine("\t" + kv.Key + ": " + string.Join(", ", kv.Value.Warheads.Select(h => h.GetType().Name + " [" + h.GetType().Assembly.GetName().Name + "]")));
				WriteFields(w, kv.Value, "\t\t", f => f.Name != "Warheads");
				var i = 0;
				foreach (var h in kv.Value.Warheads)
				{
					w.WriteLine("\t\twarhead " + i++ + ": " + h.GetType().Name + " [" + h.GetType().Assembly.GetName().Name + "]");
					WriteFields(w, h, "\t\t\t", f => true);
				}
			}
			Console.WriteLine("generals rules dump written: " + outPath);
		}
	}
}
