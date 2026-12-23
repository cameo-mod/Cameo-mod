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
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// LEARN_COUNCIL step 5b (design 02 sections 4.2, 5 and 10): the reader half of R. tools/tests/learn_council_r_golden_01.json holds hand-derived
	// vectors (R values on learn_council_golden_01.json grid points); tools/tests/test_learn_council_r.py replays the same file against the python mirror.
	[TestFixture]
	public sealed class LearnCouncilRTest
	{
		static JsonElement Golden() => JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", "learn_council_r_golden_01.json"))).RootElement;

		static long[] Longs(JsonElement array) => array.EnumerateArray().Select(e => e.GetInt64()).ToArray();

		[Test]
		public void ConstantsMatchTheGoldenFileAndTheDesign()
		{
			var g = Golden();
			Assert.That(LearnCouncilR.UMax, Is.EqualTo(g.GetProperty("u_max").GetInt64()));
			Assert.That(LearnCouncilR.RMin, Is.EqualTo(g.GetProperty("r_min").GetInt32()));
			Assert.That(LearnCouncilR.RMax, Is.EqualTo(g.GetProperty("r_max").GetInt32()));
			Assert.That(LearnCouncilR.RatePrior, Is.EqualTo(40));
			Assert.That(LearnCouncilR.RateMax, Is.EqualTo(50));
			Assert.That(LearnCouncilR.EpsPrior, Is.EqualTo(1000000L));
			Assert.That(LearnCouncilR.WMax, Is.EqualTo(1000000000L));
		}

		[Test]
		public void TheReaderSourceUsesIntegersOnlyAndHasNoGameCaller()
		{
			var dir = Path.Combine(AppContext.BaseDirectory, "source", "mods", "Cameo");
			var source = File.ReadAllText(Path.Combine(dir, "Traits", "BotModules", "LearnAll", "LearnCouncilR.cs"));
			Assert.That(source, Does.Contain("public static long UMicro("), "the right file was read");
			foreach (var token in new[] { "double", "float", "Math.Exp", "Math.Log", "Math.Pow" })
				Assert.That(source.Contains(token, StringComparison.Ordinal), Is.False, token);

			// Shadow only (step 5b): no other Cameo source names the reader until A5 is promoted (step 9).
			foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
				if (!file.EndsWith("LearnCouncilR.cs", StringComparison.Ordinal))
					Assert.That(File.ReadAllText(file), Does.Not.Contain("LearnCouncilR."), file);
		}

		[Test]
		public void UAndRMatchTheGoldenVectors()
		{
			foreach (var v in Golden().GetProperty("u").EnumerateArray())
			{
				var w = Longs(v.GetProperty("w"));
				var phi = Longs(v.GetProperty("phi"));
				var u = LearnCouncilR.UMicro(w, phi);
				Assert.That(u, Is.EqualTo(v.GetProperty("u").GetInt64()), "u at w=" + string.Join(",", w) + " phi=" + string.Join(",", phi));
				var r = v.GetProperty("r");
				if (r.ValueKind != JsonValueKind.Null)
					Assert.That(LearnCouncilR.RAt(w, phi), Is.EqualTo(r.GetInt32()), "R at u=" + u);
			}
		}

		[Test]
		public void RIsClampedTo250Through4000AndIsOneThousandAtZero()
		{
			foreach (var v in Golden().GetProperty("r_clamp").EnumerateArray())
				Assert.That(LearnCouncilR.RPermille(v.GetProperty("u").GetInt64()), Is.EqualTo(v.GetProperty("r").GetInt32()));

			// At the u clamp the R clamp holds (ExpPermille is monotone, golden 1386000 -> 3999, 1387000 -> 4003).
			Assert.That(LearnCouncilR.RPermille(LearnCouncilR.UMax), Is.InRange(3999, 4000));
			Assert.That(LearnCouncilR.RPermille(-LearnCouncilR.UMax), Is.EqualTo(250));
		}

		[Test]
		public void UValidatesTheContractLength()
		{
			Assert.Throws<ArgumentException>(() => LearnCouncilR.UMicro(new long[] { 1, 2 }, new long[] { 1 }));
		}

		[Test]
		public void A5OnR1MatchesTheGoldenVectors()
		{
			foreach (var v in Golden().GetProperty("a5_r1").EnumerateArray())
			{
				var a4 = v.GetProperty("a4").GetInt32();
				var r = v.GetProperty("r").GetInt32();
				var n = v.GetProperty("n").GetInt32();
				Assert.That(LearnCouncilR.A5R1(a4, r, n), Is.EqualTo(v.GetProperty("a5").GetInt32()), "A5 at a4=" + a4 + " r=" + r + " n=" + n);
			}
		}

		[Test]
		public void A5OnR1IsA4BitExactAtROneThousandForEveryMask()
		{
			// The short-circuit and the radicand path agree: RootRounded(A4^(n+1), n+1) == A4 for every store value and every term count (masks over
			// G, F, E, S give n = 3 or 4 on R1; 1 and 2 are covered too). 100k LCG cases plus both store bounds.
			var lcg = new Lcg(0x5EEDC0DEUL);
			for (var i = 0; i < 100000; i++)
			{
				var a4 = lcg.Next(LearnAllMath.StoreMin, LearnAllMath.StoreMax);
				var n = lcg.Next(1, 4);
				Assert.That(LearnCouncilR.A5R1(a4, 1000, n), Is.EqualTo(a4));
				Assert.That(LearnAllMath.RootRounded(BigInteger.Pow(a4, n + 1), n + 1), Is.EqualTo(a4), "radicand path at a4=" + a4 + " n=" + n);
			}

			foreach (var a4 in new[] { LearnAllMath.StoreMin, LearnAllMath.StoreMax })
				for (var n = 1; n <= 4; n++)
					Assert.That(LearnAllMath.RootRounded(BigInteger.Pow(a4, n + 1), n + 1), Is.EqualTo(a4));
		}

		[Test]
		public void A5OnR1IsMonotoneInRAndStaysInTheStore()
		{
			foreach (var a4 in new[] { 50, 700, 1000, 1500, 20000 })
				for (var n = 1; n <= 4; n++)
				{
					var last = 0;
					for (var r = LearnCouncilR.RMin; r <= LearnCouncilR.RMax; r += 25)
					{
						var a5 = LearnCouncilR.A5R1(a4, r, n);
						Assert.That(a5, Is.InRange(LearnAllMath.StoreMin, LearnAllMath.StoreMax));
						Assert.That(a5, Is.GreaterThanOrEqualTo(last), "A5 is non-decreasing in R at a4=" + a4 + " n=" + n + " r=" + r);
						last = a5;
					}
				}

			Assert.Throws<ArgumentOutOfRangeException>(() => LearnCouncilR.A5R1(1000, 2000, 0));
			Assert.Throws<ArgumentOutOfRangeException>(() => LearnCouncilR.A5R1(1000, 2000, 5));
		}

		[Test]
		public void R1TermsCountTheHeldStyle()
		{
			Assert.That(LearnCouncilR.R1Terms(0), Is.EqualTo(3));
			Assert.That(LearnCouncilR.R1Terms(-1), Is.EqualTo(3));
			Assert.That(LearnCouncilR.R1Terms(800), Is.EqualTo(4));
		}

		[Test]
		public void A5OnR2IsTheUnchangedMatchupAtROneThousandForEveryMask()
		{
			for (var mask = 0; mask < 16; mask++)
			{
				var v = new MixRoleValues((mask & 1) != 0 ? 1.2 : 0, (mask & 2) != 0 ? 0.8 : 0, (mask & 4) != 0 ? 1.5 : 0, (mask & 8) != 0 ? 0.9 : 0);
				var matchup = WaveMixCA.Matchup(v);
				var n = WaveMixCA.MatchupTerms(v);
				Assert.That(WaveMixCA.MatchupA5(matchup, 1000, n), Is.EqualTo(matchup), "bit-exact at R = 1000, mask " + mask);

				var known = (mask & 7) == 0 ? 0 : ((mask & 1) + ((mask >> 1) & 1) + ((mask >> 2) & 1));
				var expected = known == 0 ? 0 : known + ((mask & 8) != 0 ? 1 : 0);
				Assert.That(n, Is.EqualTo(expected), "R2 term count, mask " + mask);
			}
		}

		[Test]
		public void A5OnR2ScalesByTheNPlusOnethRootOfR()
		{
			Assert.That(WaveMixCA.MatchupA5(2.0, 4000, 1), Is.EqualTo(4.0).Within(1e-12));
			Assert.That(WaveMixCA.MatchupA5(1.0, 250, 1), Is.EqualTo(0.5).Within(1e-12));
			Assert.That(WaveMixCA.MatchupA5(1.0, 1600, 3), Is.EqualTo(Math.Pow(1.6, 0.25)).Within(1e-12));
			Assert.That(WaveMixCA.MatchupA5(1.0, 4000, 0), Is.EqualTo(1.0), "n = 0: Matchup's neutral value has no term to scale");
		}

		// A deterministic integer LCG (no System.Random: the case list must be the same on every machine).
		sealed class Lcg
		{
			ulong state;

			public Lcg(ulong seed)
			{
				state = seed;
			}

			public int Next(int min, int maxInclusive)
			{
				state = (state * 6364136223846793005UL) + 1442695040888963407UL;
				return min + (int)((state >> 33) % (ulong)(maxInclusive - min + 1));
			}
		}
	}
}
