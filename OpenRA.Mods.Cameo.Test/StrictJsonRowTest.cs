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
using System.Text.Json;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// T24 H3: the strict decision-log row reader. Duplicate keys fail at any depth, an absent timing is never 0, and
	// the reader accepts what BotDecisionLine really writes (the writer is the source of truth, not hand-made JSON).
	[TestFixture]
	public sealed class StrictJsonRowTest
	{
		[Test]
		public void FlatRowKeepsItsTypedFields()
		{
			var row = StrictJsonRow.Parse("{\"v\":1,\"kind\":\"decision\",\"t\":1234,\"ok\":true,\"x\":null}");

			Assert.That(row.Long("t"), Is.EqualTo(1234L));
			Assert.That(row.Str("kind"), Is.EqualTo("decision"));
			Assert.That(row.Bool("ok"), Is.EqualTo(true));
			Assert.That(row.Has("x"), Is.True, "an explicit null is present");
			Assert.That(row.Str("x"), Is.Null);
		}

		[Test]
		public void DuplicateTopLevelKeyFails()
		{
			Assert.That(() => StrictJsonRow.Parse("{\"t\":1,\"t\":2}"),
				Throws.InstanceOf<FormatException>().With.Message.Contains("duplicate key \"t\""));
		}

		[Test]
		public void DuplicateKeyWrittenWithAUnicodeEscapeFails()
		{
			// \u0074 is "t": the same key after unescaping, so it is a duplicate.
			Assert.That(() => StrictJsonRow.Parse("{\"t\":1,\"\\u0074\":2}"),
				Throws.InstanceOf<FormatException>());
		}

		[Test]
		public void DuplicateKeyInsideNestedObjectFails()
		{
			Assert.That(() => StrictJsonRow.Parse("{\"a\":{\"x\":1,\"x\":2}}"),
				Throws.InstanceOf<FormatException>());
		}

		[Test]
		public void DuplicateKeyInsideArrayElementFails()
		{
			Assert.That(() => StrictJsonRow.Parse("{\"a\":[{\"x\":1,\"x\":2}]}"),
				Throws.InstanceOf<FormatException>());
		}

		[Test]
		public void SameKeyInSiblingObjectsIsAccepted()
		{
			var row = StrictJsonRow.Parse("{\"a\":{\"x\":1},\"b\":{\"x\":2}}");

			Assert.That(row.Has("a"), Is.True);
			Assert.That(row.Has("b"), Is.True);
		}

		[Test]
		public void AbsentTimingIsNotReadAsZero()
		{
			var row = StrictJsonRow.Parse("{\"t\":1}");

			Assert.That(row.Has("ms"), Is.False);
			Assert.That(row.Long("ms"), Is.Null, "an absent field is null, never 0");
			Assert.That(() => { row.RequireLong("ms"); },
				Throws.InstanceOf<FormatException>().With.Message.Contains("missing"));
		}

		[Test]
		public void ExplicitNullTimingIsNotReadAsZero()
		{
			var row = StrictJsonRow.Parse("{\"ms\":null}");

			Assert.That(row.Has("ms"), Is.True, "a dropped timing is written as an explicit field");
			Assert.That(row.Long("ms"), Is.Null);
			Assert.That(() => { row.RequireLong("ms"); },
				Throws.InstanceOf<FormatException>().With.Message.Contains("null"));
		}

		[Test]
		public void WrongTypeFails()
		{
			var row = StrictJsonRow.Parse("{\"t\":\"1\",\"ok\":1}");

			Assert.That(() => { row.Long("t"); }, Throws.InstanceOf<FormatException>());
			Assert.That(() => { row.Bool("ok"); }, Throws.InstanceOf<FormatException>());
		}

		[Test]
		public void MalformedOrTrailingContentFails()
		{
			Assert.That(() => StrictJsonRow.Parse("{\"t\":1} x"), Throws.InstanceOf<JsonException>());
			Assert.That(() => StrictJsonRow.Parse("[1]"), Throws.InstanceOf<JsonException>());
			Assert.That(() => StrictJsonRow.Parse("{\"t\":1,}"), Throws.InstanceOf<JsonException>());
		}

		[Test]
		public void ReadsWhatBotDecisionLineWrites()
		{
			var line = BotDecisionLine.Begin("decision", 1234, "mcv_expansion")
				.Int("seat", 2)
				.Bool("chosen", true)
				.Long("seed", 987654321012L)
				.Build();

			var row = StrictJsonRow.Parse(line);

			Assert.That(row.Long("v"), Is.EqualTo(1L));
			Assert.That(row.Str("kind"), Is.EqualTo("decision"));
			Assert.That(row.Long("t"), Is.EqualTo(1234L));
			Assert.That(row.Str("module"), Is.EqualTo("mcv_expansion"));
			Assert.That(row.Long("seat"), Is.EqualTo(2L));
			Assert.That(row.Bool("chosen"), Is.EqualTo(true));
			Assert.That(row.Long("seed"), Is.EqualTo(987654321012L));
		}

		[Test]
		public void EscapedStringFromTheWriterComesBackUnchanged()
		{
			const string Original = "a\"b\\c\nd\te";
			var line = BotDecisionLine.Begin("state", 0).Str("name", Original).Build();

			Assert.That(StrictJsonRow.Parse(line).Str("name"), Is.EqualTo(Original));
		}

		[Test]
		public void WriterNullTimingIsReadAsNullNotZero()
		{
			var line = BotDecisionLine.Begin("decision", 5).Str("timing", null).Build();
			var row = StrictJsonRow.Parse(line);

			Assert.That(row.Has("timing"), Is.True);
			Assert.That(row.Long("timing"), Is.Null);
			Assert.That(() => { row.RequireLong("timing"); }, Throws.InstanceOf<FormatException>());
		}

		[Test]
		public void ContentEqualsComparesArraysAndObjectsByValue()
		{
			// Two rows parsed separately hold separate lists and dictionaries: equal by value, different by reference.
			const string Text = "{\"a\":[1,{\"x\":\"y\"}],\"b\":{\"c\":[true]}}";
			var first = StrictJsonRow.Parse(Text);
			var second = StrictJsonRow.Parse(Text);

			Assert.That(first.ContentEquals(second), Is.True);
			Assert.That(first.ContentEquals(StrictJsonRow.Parse("{\"a\":[1,{\"x\":\"z\"}],\"b\":{\"c\":[true]}}")), Is.False);
			Assert.That(first.ContentEquals(StrictJsonRow.Parse("{\"a\":[1,{\"x\":\"y\"}]}")), Is.False);
			Assert.That(first.ContentEquals(StrictJsonRow.Parse("{\"a\":[1,{\"x\":\"y\"},2],\"b\":{\"c\":[true]}}")), Is.False);
		}
	}
}
