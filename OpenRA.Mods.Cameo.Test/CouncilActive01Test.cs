// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;
#if CAMEO_DEV_LOGGING
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenRA.Mods.CA.Traits.BotModules;
using Sample = OpenRA.Mods.Cameo.Traits.BotModules.CouncilKernel.Sample;
#endif

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class CouncilActive01Test
	{
#if CAMEO_DEV_LOGGING
		[Test]
		public void MissBudgetAndChangedRowsArePerSeat()
		{
			var seat = new CouncilBudget();
			Assert.That(seat.Take(11), Is.True);
			Assert.That(seat.Take(11), Is.False);
			Assert.That(new CouncilBudget().Take(11), Is.True);
			Assert.That(seat.Take(12), Is.True);
			for (var i = 0; i < 8; i++)
				Assert.That(seat.LogRead(11, false, out _), Is.True);

			Assert.That(seat.LogRead(12, false, out _), Is.False);
			Assert.That(seat.LogRead(13, true, out var missed), Is.True);
			Assert.That(missed, Is.EqualTo(1));
			Assert.That(seat.LogRead(249, false, out _), Is.False);
			Assert.That(seat.LogRead(250, false, out missed), Is.True);
			Assert.That(missed, Is.EqualTo(1));
		}
#endif

		[Test]
		public void OnlyGenericLearnAllIsArmedAndReleaseHasNoReader()
		{
			Assert.That(new LearnAllBotModuleInfo().LearnCouncilActive, Is.False);
			var ai = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source/packaging/ai.yaml")).Replace("\r\n", "\n");
			Assert.That(ai.Split("LearnCouncilActive: true").Length, Is.EqualTo(2));
			Assert.That(ai, Does.Contain("\tLearnAllBotModule:\n\t\tRequiresCondition: genericbot && learn_all\n\t\tLearnedFile: ai/learned/learn_all.yaml\n\t\tRefreshTicks: 250\n\t\tLearnCouncilActive: true\n"));
#if !CAMEO_DEV_LOGGING
			Assert.That(typeof(LearnAllBotModule).Assembly.GetType("OpenRA.Mods.Cameo.Traits.BotModules.CouncilExport"), Is.Null);
#endif
		}

#if CAMEO_DEV_LOGGING
		static CouncilQuery Query() => new("x", null, [], new Dictionary<string, int> { ["y"] = 1 }, 3, "y");

		[Test]
		public void BUsesRoundedSharesAndCMaintainsExactOverlap()
		{
			var q = Query();
			Assert.That(q.Enemy("y"), Is.EqualTo(667));
			// A 2/3 public share (one visible, two anonymous, main y) overlaps 2/3 of a pure y row.
			var all = new CouncilQuery("x", null, [], new Dictionary<string, int>(), 0, "y");
			Assert.That(CouncilKernel.Kernel(q, new Sample(all, 1000, 0)), Is.EqualTo(958));
			Assert.That(LearnCouncilB.Value([new("pair", "x", "y", 0, 1000000), new("1", null, null, 0, -667000)], q), Is.EqualTo(1000));
			Assert.That(LearnCouncilB.Value([new("1", null, null, 0, 693147)], q), Is.EqualTo(2000));
			Assert.That(LearnCouncilB.Value([new("1", null, null, 0, -4000000)], q), Is.EqualTo(50));
		}

		[Test]
		public void IndependentGameMassAndAbstention()
		{
			var q = new CouncilQuery("x", null, [], new Dictionary<string, int>(), 0, "y");
			var hit = new Sample(q, 2000, 0);
			var far = new Sample(q, 2000, 1000);
			Assert.That(CouncilKernel.Value([[hit, hit, hit]], q, out var reason), Is.Null);
			Assert.That(reason, Is.EqualTo("support"));
			Assert.That(CouncilKernel.Value([[far], [far], [far]], q, out reason), Is.Null);
			Assert.That(reason, Is.EqualTo("mass"));
			Assert.That(CouncilKernel.Value([[hit, hit], [far], [far]], q, out reason), Is.EqualTo(1500));
			Assert.That(reason, Is.Null);
			Assert.That(CouncilKernel.Blend(1000, null, 1500), Is.EqualTo(1167));
			Assert.That(CouncilKernel.Blend(1000, 2000, 1500), Is.EqualTo(1500));
			Assert.That(CouncilKernel.Blend(1017, null, null), Is.EqualTo(1017));
		}

		[Test]
		public void ParseRefusesAnotherSnapshotCalibrationOrSupportClaim()
		{
			var policy = new string('a', 64);
			var fields = ContextFeatureVector.SchemaFields(ContextFeatureKind.Map);
			var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("cameo-map-features|v2|" + string.Join("|", fields)))).ToLowerInvariant();
			byte[] Data(int h, int games) => JsonSerializer.SerializeToUtf8Bytes(new
			{
				format = "learn_council_active", version = 1, source_kind = "preview", policy_hash = policy,
				feature_contract = new { version = 2, sha256 = sha, features = Array.Empty<int>() },
				kappa = new { value = 20000, source = "prior_max" },
				weights = new { a = 334, b = 333, c = 333, source = "fixed_orch_1223" },
				c_params = new { tau = 2000, h, delta_f = 250, delta_s = 250, delta_e = 250 },
				entries = new[] { new { table = "any", knob = "k",
					b = new { games, reason = (string)null, coefficients = new[] { new { column = new[] { "1" }, beta_micro = 0 } } },
					c = new { slots = Enumerable.Range(1, 3).Select(seq => new
					{
						seq,
						rows = new[] { new { own = "x", main = "y", style = (string)null, enemies = Array.Empty<int>(), total = 0, phi = Array.Empty<int>(), label = 1500 } }
					}).ToArray() } } }
			});
			var parsed = CouncilExport.Parse(Data(2000, 20), policy, null);
			Assert.That(parsed.Phi, Is.Empty);
			var entry = parsed.Entries[("any", "k")];
			var q = new CouncilQuery("x", null, parsed.Phi, new Dictionary<string, int>(), 0, "y");
			var b = LearnCouncilB.Value(entry.Terms, q);
			var c = CouncilKernel.Value(entry.Slots, q, out var reason);
			Assert.That(reason, Is.Null);
			Assert.That(b, Is.EqualTo(1000));
			Assert.That(c, Is.EqualTo(1300));
			Assert.That(CouncilKernel.Blend(900, b, c), Is.EqualTo(1067));
			Assert.Throws<InvalidDataException>(() => CouncilExport.Parse(Data(2000, 19), policy, null));
			Assert.Throws<InvalidDataException>(() => CouncilExport.Parse(Data(2000, 20), new string('b', 64), null));
			Assert.That(Assert.Throws<InvalidDataException>(() => CouncilExport.Parse(Data(2001, 20), policy, null)).Message, Is.EqualTo("calibration_mismatch"));
		}

		[Test, Explicit("Run separately on the DEV smoke host, after warm-up")]
		public void FullBankObservation()
		{
			var q = Query();
			var slot = Enumerable.Repeat(new Sample(q, 1100, 100), 64).ToArray();
			var bank = Enumerable.Repeat(slot, 64).ToArray();
			long peak = 0;
			for (var i = 0; i < 111; i++)
			{
				var start = Stopwatch.GetTimestamp();
				var value = CouncilKernel.Value(bank, q, out _);
				if (i > 10)
					peak = Math.Max(peak, Stopwatch.GetTimestamp() - start);
				Assert.That(value, Is.Not.Null);
			}

			Assert.That(peak * 200, Is.LessThan(Stopwatch.Frequency));
		}
#endif
	}
}
