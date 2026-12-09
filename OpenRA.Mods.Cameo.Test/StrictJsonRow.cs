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
using System.Text;
using System.Text.Json;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// T24 H3 (PERF-SLOW-ROW users first): a strict reader for one decision-log row. It walks Utf8JsonReader tokens, so a
	/// duplicate key fails at any depth. JsonDocument keeps the last of two equal keys without a word, which hides a writer
	/// bug. An absent field is never read as 0: Long and Str return null for it, and RequireLong throws, so a dropped timing
	/// has to be written as an explicit null to be read at all.
	/// </summary>
	public sealed class StrictJsonRow
	{
		readonly Dictionary<string, object> fields;

		StrictJsonRow(Dictionary<string, object> fields)
		{
			this.fields = fields;
		}

		/// <summary>The keys of the top-level object, in no particular order.</summary>
		public IEnumerable<string> Keys => fields.Keys;

		/// <summary>True when the key is present at the top level, even with a JSON null value.</summary>
		public bool Has(string name) => fields.ContainsKey(name);

		/// <summary>A string field: null when the key is absent or JSON null. A present non-string value throws.</summary>
		public string Str(string name)
		{
			if (!fields.TryGetValue(name, out var value) || value == null)
				return null;

			return value as string ?? throw new FormatException($"field \"{name}\" is not a string");
		}

		/// <summary>An integer field: null when the key is absent or JSON null (never 0). A present non-integer throws.</summary>
		public long? Long(string name)
		{
			if (!fields.TryGetValue(name, out var value) || value == null)
				return null;

			return value is long number ? number : throw new FormatException($"field \"{name}\" is not an integer");
		}

		/// <summary>A timing or count that must be there: throws when the key is absent or JSON null, so it is never read as 0.</summary>
		public long RequireLong(string name) =>
			Long(name) ?? throw new FormatException(Has(name)
				? $"field \"{name}\" is null"
				: $"field \"{name}\" is missing");

		/// <summary>A boolean field: null when the key is absent or JSON null. A present non-boolean throws.</summary>
		public bool? Bool(string name)
		{
			if (!fields.TryGetValue(name, out var value) || value == null)
				return null;

			return value is bool flag ? flag : throw new FormatException($"field \"{name}\" is not a boolean");
		}

		/// <summary>Parses one row. It must be a single JSON object with no trailing content; any duplicate key at any depth throws
		/// FormatException, and malformed JSON throws JsonException.</summary>
		public static StrictJsonRow Parse(string line)
		{
			ArgumentNullException.ThrowIfNull(line);

			var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(line),
				new JsonReaderOptions { CommentHandling = JsonCommentHandling.Disallow });

			if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
				throw new JsonException("a row must be one JSON object");

			var map = ReadObject(ref reader);
			if (reader.Read())
				throw new JsonException("trailing content after the row");

			return new StrictJsonRow(map);
		}

		/// <summary>Structural equality of two rows: the same keys with equal values, where arrays and nested objects compare by
		/// content, never by reference (a plain record or list comparison would call two equal rows different).</summary>
		public bool ContentEquals(StrictJsonRow other)
		{
			ArgumentNullException.ThrowIfNull(other);
			return ValueEquals(fields, other.fields);
		}

		static bool ValueEquals(object a, object b)
		{
			switch (a)
			{
				case null:
					return b == null;
				case Dictionary<string, object> mapA:
				{
					if (b is not Dictionary<string, object> mapB || mapA.Count != mapB.Count)
						return false;

					foreach (var kv in mapA)
						if (!mapB.TryGetValue(kv.Key, out var other) || !ValueEquals(kv.Value, other))
							return false;

					return true;
				}

				case List<object> listA:
				{
					if (b is not List<object> listB || listA.Count != listB.Count)
						return false;

					for (var i = 0; i < listA.Count; i++)
						if (!ValueEquals(listA[i], listB[i]))
							return false;

					return true;
				}

				default:
					return a.Equals(b);
			}
		}

		// Reads the object whose StartObject token is the current token; leaves the reader on its EndObject.
		static Dictionary<string, object> ReadObject(ref Utf8JsonReader reader)
		{
			var map = new Dictionary<string, object>(StringComparer.Ordinal);
			while (reader.Read())
			{
				if (reader.TokenType == JsonTokenType.EndObject)
					return map;

				if (reader.TokenType != JsonTokenType.PropertyName)
					throw new JsonException($"expected a property name, found {reader.TokenType}");

				var name = reader.GetString();
				if (map.ContainsKey(name))
					throw new FormatException($"duplicate key \"{name}\"");

				if (!reader.Read())
					throw new JsonException($"no value after key \"{name}\"");

				map[name] = ReadValue(ref reader);
			}

			throw new JsonException("unterminated object");
		}

		static List<object> ReadArray(ref Utf8JsonReader reader)
		{
			var list = new List<object>();
			while (reader.Read())
			{
				if (reader.TokenType == JsonTokenType.EndArray)
					return list;

				list.Add(ReadValue(ref reader));
			}

			throw new JsonException("unterminated array");
		}

		// Reads the value whose first token is the current token.
		static object ReadValue(ref Utf8JsonReader reader)
		{
			switch (reader.TokenType)
			{
				case JsonTokenType.String:
					return reader.GetString();
				case JsonTokenType.Number:
					if (reader.TryGetInt64(out var integer))
						return integer;

					return reader.GetDouble();
				case JsonTokenType.True:
					return true;
				case JsonTokenType.False:
					return false;
				case JsonTokenType.Null:
					return null;
				case JsonTokenType.StartObject:
					return ReadObject(ref reader);
				case JsonTokenType.StartArray:
					return ReadArray(ref reader);
				default:
					throw new JsonException($"unexpected token {reader.TokenType}");
			}
		}
	}
}
