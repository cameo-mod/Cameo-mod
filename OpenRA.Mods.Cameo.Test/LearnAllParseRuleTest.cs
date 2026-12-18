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

using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// LEARN_COUNCIL step 1, the Parse rule (fleet pending/LEARN_COUNCIL_01_DESIGN_02.md section 8): versions are additive only. A newer version is read for its known
	// keys, its unknown top-level entries and unknown knob children are kept opaque (LearnTable.Extra, LearnKnobAxes.Extra) and written back verbatim, and the result
	// is never an empty table. PR-1..PR-3 for the C# reader and the test-only writer; PR-4 (strict parse) and PR-5 (promoter) are python only, in
	// tools/tests/test_learn_all_parse_rule.py, on the same texts (the python ones also carry the fitter's LastSeq / Games bookkeeping, which this reader ignores).
	[TestFixture]
	public sealed class LearnAllParseRuleTest
	{
		const string Knob = "wave_role.frontline";

		const string V1 = "BotLearnAll:\n\tVersion: 1\n\tApplied:\n\t\tg1|any|wave_role.frontline:\n\t\tg1|rush|wave_role.frontline:\n"
			+ "\tKnob@any__wave_role.frontline:\n\t\tGlobal: 1200\n\t\tOwn@gdi: 900\n\t\tEnemy@allies: 700\n\t\tEnemy@nod: 1500\n\t\tStyle@boom: 1100\n"
			+ "\tKnob@rush__wave_role.frontline:\n\t\tGlobal: 1300\n";

		const string StyleLine = "\t\tStyle@boom: 1100\n";

		// The unknown entries of a (hypothetical) version 3, each block already in ordinal key order: two knob children and four top-level entries, one nested two deep.
		const string KnobExtra = "\t\tMapW@f01: 950\n\t\tMapW@f02: 1040\n";
		const string TopExtra = "\tChampion: A4\n"
			+ "\tCouncil@wave_role:\n\t\tA: 600\n\t\tB: 200\n\t\tC: 200\n\t\tAuthority: 0\n"
			+ "\tFeatureContract: 0123456789abcdef\n"
			+ "\tResponse@rush__wave_role.frontline:\n\t\tKappa: 500\n\t\tState:\n\t\t\tW0: -12\n";

		static readonly string V3 = V1.Replace("\tVersion: 1\n", "\tVersion: 3\n").Replace(StyleLine, StyleLine + KnobExtra) + TopExtra;

		// The same version-3 content with the unknown entries interleaved with the known ones (not the writer's order).
		static readonly string V3Mixed = V1
			.Replace("BotLearnAll:\n\tVersion: 1\n", "BotLearnAll:\n\tFeatureContract: 0123456789abcdef\n\tVersion: 3\n\tChampion: A4\n")
			.Replace("\t\tGlobal: 1200\n", "\t\tMapW@f02: 1040\n\t\tGlobal: 1200\n")
			.Replace(StyleLine, StyleLine + "\t\tMapW@f01: 950\n")
			.Replace("\tKnob@rush__", "\tResponse@rush__wave_role.frontline:\n\t\tKappa: 500\n\t\tState:\n\t\t\tW0: -12\n\tKnob@rush__")
			+ "\tCouncil@wave_role:\n\t\tA: 600\n\t\tB: 200\n\t\tC: 200\n\t\tAuthority: 0\n";

		static readonly string[] OpaqueBlocks =
		[
			KnobExtra, "\tChampion: A4\n", "\tCouncil@wave_role:\n\t\tA: 600\n\t\tB: 200\n\t\tC: 200\n\t\tAuthority: 0\n", "\tFeatureContract: 0123456789abcdef\n",
			"\tResponse@rush__wave_role.frontline:\n\t\tKappa: 500\n\t\tState:\n\t\t\tW0: -12\n"
		];

		static byte[] Bytes(string text) => System.Text.Encoding.UTF8.GetBytes(text);

		static LearnLoadResult Load(string text) => LearnAllLoader.Load(() => "p", _ => true, _ => new MemoryStream(Bytes(text)), "learn_all.yaml");

		static int[] Resolved(LearnTable t) =>
		[
			t.Resolve("any", Knob, "gdi", ["nod"], "nod", "boom"),
			t.Resolve("any", Knob, "gdi", ["nod", "allies"], "nod", null),
			t.Resolve("rush", Knob, "allies", ["nod"], "", null),
			t.Resolve("turtle", Knob, null, [], null, "boom"),
			t.Resolve(null, Knob, "gdi", ["allies", "nod", "nod"], "allies", "unseen"),
		];

		static void AssertSameKnownTable(LearnTable actual, LearnTable expected, string what)
		{
			Assert.That(actual.AppliedGames, Is.EqualTo(expected.AppliedGames), what);
			Assert.That(actual.Personalities.Keys, Is.EqualTo(expected.Personalities.Keys), what);
			foreach (var (personality, knobs) in expected.Personalities)
			{
				Assert.That(actual.Personalities[personality].Keys, Is.EqualTo(knobs.Keys), what + " " + personality);
				foreach (var (knob, axes) in knobs)
				{
					var other = actual.Personalities[personality][knob];
					Assert.That(other.Global, Is.EqualTo(axes.Global), what);
					Assert.That(other.OwnFaction, Is.EqualTo(axes.OwnFaction), what);
					Assert.That(other.EnemyFaction, Is.EqualTo(axes.EnemyFaction), what);
					Assert.That(other.Style, Is.EqualTo(axes.Style), what);
				}
			}

			Assert.That(Resolved(actual), Is.EqualTo(Resolved(expected)), what + ": every decision value");
		}

		[Test]
		public void PR1EveryKeyOfAVersionOneFileResolvesByteIdentically()
		{
			Assert.That(LearnAllSnapshot.TryParseText(V1, out var table, out var reason), Is.True);
			Assert.That(reason, Is.Null);
			Assert.That(LearnAllSnapshotWriter.Write(table), Is.EqualTo(V1), "every v1 key reads back byte-identically");
			Assert.That(table.FileVersion, Is.EqualTo(1));
			Assert.That(table.ExtraCount, Is.EqualTo(0));
			Assert.That(table.Extra, Is.Empty);

			var any = table.Find("any", Knob);
			Assert.That(any.Global, Is.EqualTo(1200));
			Assert.That(any.OwnFaction["gdi"], Is.EqualTo(900));
			Assert.That(any.EnemyFaction["allies"], Is.EqualTo(700));
			Assert.That(any.EnemyFaction["nod"], Is.EqualTo(1500));
			Assert.That(any.Style["boom"], Is.EqualTo(1100));
			Assert.That(any.Extra, Is.Empty);
			Assert.That(table.Find("rush", Knob).Global, Is.EqualTo(1300));
			Assert.That(table.Resolve("any", Knob, "gdi", ["nod"], "nod", "boom"), Is.EqualTo(LearnAllMath.Resolve(1200, 900, 1500, 1100)));
			Assert.That(table.Resolve("rush", Knob, "gdi", ["nod"], "nod", null), Is.EqualTo(LearnAllMath.Resolve(1300, 1300, 1300, 0)));

			var loaded = Load(V1);
			Assert.That(loaded.Status, Is.EqualTo("loaded"));
			Assert.That(LearnAllSnapshotWriter.Write(loaded.Table), Is.EqualTo(V1));
		}

		[Test]
		public void PR2AVersionThreeFileWithUnknownKeysLoadsTheVersionOneTable()
		{
			var one = LearnAllSnapshot.ParseText(V1);
			foreach (var text in new[] { V3, V3Mixed })
			{
				Assert.That(LearnAllSnapshot.TryParseText(text, out var three, out _), Is.True, "a newer version is readable");
				Assert.That(three.FileVersion, Is.EqualTo(3));
				AssertSameKnownTable(three, one, "v3 vs v1");
				Assert.That(LearnAllSnapshotWriter.Write(three).Replace("\tVersion: 3\n", "\tVersion: 1\n").Replace(KnobExtra, "").Replace(TopExtra, ""),
					Is.EqualTo(LearnAllSnapshotWriter.Write(one)), "the known table is byte-identical to the v1 file without the unknown keys");

				Assert.That(three.ExtraCount, Is.EqualTo(6), "4 top-level entries + 2 knob children are counted");
				Assert.That(three.Extra.Keys, Is.EqualTo(new[] { "Champion", "Council@wave_role", "FeatureContract", "Response@rush__wave_role.frontline" }), "ordinal key order");
				Assert.That(three.Find("any", Knob).Extra.Keys, Is.EqualTo(new[] { "MapW@f01", "MapW@f02" }));
				Assert.That(three.Find("rush", Knob).Extra, Is.Empty);
				Assert.That(three.Extra["Response@rush__wave_role.frontline"].Value.Nodes.Single(n => n.Key == "State").Value.Nodes.Single().Value.Value, Is.EqualTo("-12"),
					"an opaque subtree is kept whole");

				var loaded = Load(text);
				Assert.That(loaded.Status, Is.EqualTo("loaded"), "never an empty table, never an error");
				Assert.That(loaded.PolicyHash, Is.EqualTo(LearnAllPolicy.Hash(Bytes(text))));
				AssertSameKnownTable(loaded.Table, one, "loader v3 vs v1");
			}
		}

		[Test]
		public void PR3ParseThenWriteKeepsTheUnknownKeysByteIdenticalAndVersionThree()
		{
			Assert.That(LearnAllSnapshotWriter.Write(LearnAllSnapshot.ParseText(V3)), Is.EqualTo(V3), "the canonical v3 text round-trips byte-identically");
			var written = LearnAllSnapshotWriter.Write(LearnAllSnapshot.ParseText(V3Mixed));
			Assert.That(written, Is.EqualTo(V3), "known entries first, then every opaque entry verbatim in ordinal key order");
			Assert.That(written, Does.StartWith("BotLearnAll:\n\tVersion: 3\n"), "Version = max(own, file)");
			foreach (var block in OpaqueBlocks)
				Assert.That(written, Does.Contain(block));
			Assert.That(LearnAllSnapshotWriter.Write(LearnAllSnapshot.ParseText(written)), Is.EqualTo(written), "stable");
			Assert.That(LearnAllSnapshotWriter.Write(new LearnTable()), Does.StartWith("BotLearnAll:\n\tVersion: 1\n"), "a new table carries the reader's own version");
			Assert.That(LearnAllSnapshotWriter.Write(LearnAllSnapshot.ParseText(V3), includeApplied: false), Does.EndWith(TopExtra), "opaque entries are not bookkeeping");
		}

		[Test]
		public void ATrainerStepKeepsTheOpaqueEntriesWithTheirEntryAndNeverCopiesThem()
		{
			var table = LearnAllSnapshot.ParseText(V3);
			Assert.That(LearnAllTrainer.ApplyGame(table, "g2", Knob, [new SeatObservation("turtle", "gdi", [new EnemyObservation("nod")], "nod", "boom", 1.0)]), Is.True);
			var written = LearnAllSnapshotWriter.Write(table);
			Assert.That(written, Does.StartWith("BotLearnAll:\n\tVersion: 3\n"));
			Assert.That(written, Does.EndWith(TopExtra));
			var any = written.IndexOf("\tKnob@any__", System.StringComparison.Ordinal);
			var rush = written.IndexOf("\tKnob@rush__", System.StringComparison.Ordinal);
			Assert.That(written.Substring(any, rush - any), Does.Contain(KnobExtra), "the stepped knob keeps its opaque children, after its known children");
			Assert.That(table.Find("turtle", Knob).Extra, Is.Empty, "a new personality table starts from the global axes only");
			Assert.That(table.Find("any", Knob).Clone().Extra, Is.Empty, "Clone copies the four axes only");
		}

		[Test]
		public void TheSameVersionIgnoresUnknownKeysAsAlwaysAndARepeatedOpaqueKeyKeepsTheFirst()
		{
			var same = LearnAllSnapshot.ParseText(V1.Replace(StyleLine, StyleLine + KnobExtra) + TopExtra);
			Assert.That(same.ExtraCount, Is.EqualTo(0), "1..Version is read as today: an unknown key is ignored, nothing is kept");
			Assert.That(LearnAllSnapshotWriter.Write(same), Is.EqualTo(V1));

			var repeated = LearnAllSnapshot.ParseText(V3 + "\tChampion: A5\n");
			Assert.That(repeated.Extra["Champion"].Value.Value, Is.EqualTo("A4"), "deterministic: the first of a repeated key wins");
			Assert.That(repeated.ExtraCount, Is.EqualTo(6));
		}
	}
}
