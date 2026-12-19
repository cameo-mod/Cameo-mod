#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// LEARN_COUNCIL step 2 (design 02 section 10, Fable C3 and C4): the integer kit. tools/tests/learn_council_golden_01.json is written by
	// tools/ai/gen_learn_council_tables.py from the python mirror (tools/ai/learn_council_kit.py) and replayed here against the C# kit;
	// tools/tests/test_learn_council_kit.py replays the same file against the python side.
	[TestFixture]
	public sealed class LearnCouncilKitTest
	{
		static readonly string[] BannedTokens = ["double", "float", "Math.Exp", "Math.Log", "Math.Pow"];

		static JsonElement Golden() => JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "learn_council_golden_01.json"))).RootElement;

		static BigInteger Big(JsonElement e) => BigInteger.Parse(e.GetString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

		[Test]
		public void ExpPermilleOfZeroIsExactlyOneThousand()
		{
			Assert.That(LearnCouncilKit.ExpPermille(0), Is.EqualTo(1000));
		}

		[Test]
		public void ExpPermilleIsMonotoneAtEveryThousandMicroStepOverTheRange()
		{
			var previous = LearnCouncilKit.ExpPermille(LearnCouncilKit.ExpMinMicro);
			for (var x = LearnCouncilKit.ExpMinMicro + 1000; x <= LearnCouncilKit.ExpMaxMicro; x += 1000)
			{
				var value = LearnCouncilKit.ExpPermille(x);
				Assert.That(value, Is.GreaterThanOrEqualTo(previous), x.ToString(CultureInfo.InvariantCulture));
				previous = value;
			}
		}

		[Test]
		public void ExpPermilleIsMonotoneAtEveryIntegerInWindows()
		{
			// Fable N2 (R_LEARN_COUNCIL_KIT_3F1E9E0F_FABLE_01): every integer around 0, both ends, and every k boundary (x = j x ln 2 x 10^6, j != 0).
			var starts = new List<long> { LearnCouncilKit.ExpMinMicro, -5000, LearnCouncilKit.ExpMaxMicro - 5000 };
			var ends = new List<long> { LearnCouncilKit.ExpMinMicro + 5000, 5000, LearnCouncilKit.ExpMaxMicro };
			for (var j = -4L; j <= 4; j++)
			{
				if (j == 0)
					continue;
				starts.Add(j * 693147 - 3000);
				ends.Add(j * 693147 + 3000);
			}

			for (var w = 0; w < starts.Count; w++)
			{
				var previous = LearnCouncilKit.ExpPermille(starts[w]);
				for (var x = starts[w] + 1; x <= ends[w]; x++)
				{
					var value = LearnCouncilKit.ExpPermille(x);
					Assert.That(value, Is.GreaterThanOrEqualTo(previous), x.ToString(CultureInfo.InvariantCulture));
					previous = value;
				}
			}
		}

		[Test]
		public void ExpPermilleClampsItsInputToTheRange()
		{
			var low = LearnCouncilKit.ExpPermille(LearnCouncilKit.ExpMinMicro);
			var high = LearnCouncilKit.ExpPermille(LearnCouncilKit.ExpMaxMicro);
			Assert.That(low, Is.EqualTo(50), "round(1000 e^-3) = round(49.79)");
			Assert.That(high, Is.EqualTo(20086), "round(1000 e^3) = round(20085.54)");
			Assert.That(LearnCouncilKit.ExpPermille(-5000000), Is.EqualTo(low));
			Assert.That(LearnCouncilKit.ExpPermille(long.MinValue), Is.EqualTo(low));
			Assert.That(LearnCouncilKit.ExpPermille(5000000), Is.EqualTo(high));
			Assert.That(LearnCouncilKit.ExpPermille(long.MaxValue), Is.EqualTo(high));
		}

		[Test]
		public void TheKitConstantsMatchTheGoldenFile()
		{
			var golden = Golden();
			Assert.That(LearnCouncilKit.Ln2Q32, Is.EqualTo(golden.GetProperty("ln2_q32").GetInt64()));
			Assert.That(LearnCouncilKit.ExpTerms, Is.EqualTo(golden.GetProperty("exp_terms").GetInt32()));
			var range = golden.GetProperty("exp_range");
			Assert.That(LearnCouncilKit.ExpMinMicro, Is.EqualTo(range.GetProperty("min").GetInt64()));
			Assert.That(LearnCouncilKit.ExpMaxMicro, Is.EqualTo(range.GetProperty("max").GetInt64()));
			Assert.That(range.GetProperty("count").GetInt32(), Is.EqualTo(6001));
		}

		[Test]
		public void All6001GoldenExpPermillePointsMatchThePythonMirror()
		{
			var golden = Golden().GetProperty("exp_permille");
			var count = 0;
			for (var x = LearnCouncilKit.ExpMinMicro; x <= LearnCouncilKit.ExpMaxMicro; x += 1000)
			{
				var key = x.ToString(CultureInfo.InvariantCulture);
				Assert.That(golden.TryGetProperty(key, out var expect), Is.True, "golden point " + key);
				Assert.That(LearnCouncilKit.ExpPermille(x), Is.EqualTo(expect.GetInt32()), key);
				count++;
			}

			Assert.That(count, Is.EqualTo(6001));
			Assert.That(golden.EnumerateObject().Count(), Is.EqualTo(6001), "the golden file holds exactly the 6001 points");
		}

		[Test]
		public void FloorDivGoldenCasesMatchOnBothOverloads()
		{
			var golden = Golden();
			foreach (var c in golden.GetProperty("floor_div").EnumerateArray())
			{
				var num = c.GetProperty("num").GetInt64();
				var den = c.GetProperty("den").GetInt64();
				var expect = c.GetProperty("expect").GetInt64();
				Assert.That(LearnCouncilKit.FloorDiv(num, den), Is.EqualTo(expect), c.ToString());
				Assert.That(LearnCouncilKit.FloorDiv(new BigInteger(num), new BigInteger(den)), Is.EqualTo(new BigInteger(expect)), c.ToString());
			}

			foreach (var c in golden.GetProperty("floor_div_big").EnumerateArray())
				Assert.That(LearnCouncilKit.FloorDiv(Big(c.GetProperty("num")), Big(c.GetProperty("den"))), Is.EqualTo(Big(c.GetProperty("expect"))), c.ToString());
		}

		[Test]
		public void RoundHalfAwayGoldenCasesMatchOnBothOverloads()
		{
			var golden = Golden();
			foreach (var c in golden.GetProperty("round_half_away").EnumerateArray())
			{
				var num = c.GetProperty("num").GetInt64();
				var den = c.GetProperty("den").GetInt64();
				var expect = c.GetProperty("expect").GetInt64();
				Assert.That(LearnCouncilKit.RoundHalfAway(num, den), Is.EqualTo(expect), c.ToString());
				Assert.That(LearnCouncilKit.RoundHalfAway(new BigInteger(num), new BigInteger(den)), Is.EqualTo(new BigInteger(expect)), c.ToString());
			}

			foreach (var c in golden.GetProperty("round_half_away_big").EnumerateArray())
				Assert.That(LearnCouncilKit.RoundHalfAway(Big(c.GetProperty("num")), Big(c.GetProperty("den"))), Is.EqualTo(Big(c.GetProperty("expect"))), c.ToString());
		}

		[Test]
		public void RoundHalfAwayIsItsFloorDivDefinitionOnASignedGrid()
		{
			for (long num = -25; num <= 25; num++)
			{
				for (long den = 1; den <= 8; den++)
				{
					var definition = Math.Sign(num) * LearnCouncilKit.FloorDiv((2 * Math.Abs(num)) + den, 2 * den);
					Assert.That(LearnCouncilKit.RoundHalfAway(num, den), Is.EqualTo(definition), $"{num}/{den}");
					Assert.That(LearnCouncilKit.RoundHalfAway(-num, den), Is.EqualTo(-LearnCouncilKit.RoundHalfAway(num, den)), $"odd symmetry {num}/{den}");
				}
			}
		}

		[Test]
		public void TheKitSourceUsesIntegersOnly()
		{
			var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods", "Cameo", "Traits", "BotModules", "LearnAll", "LearnCouncilKit.cs"));
			Assert.That(source, Does.Contain("public static int ExpPermille(long x)"), "the right file was read");
			foreach (var token in BannedTokens)
				Assert.That(source.Contains(token, StringComparison.Ordinal), Is.False, token);
		}
	}
}
