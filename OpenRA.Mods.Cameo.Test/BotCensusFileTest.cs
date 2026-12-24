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
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// CENSUS-ONE-SOURCE-01 S2: the bot census loader. Pure: the file system is injected, so no world is needed.
	// The committed file is read from the repository (found by walking up from the test directory, as in WeaponModelParityTest).
	[TestFixture]
	public sealed class BotCensusFileTest
	{
		const string Body =
			"# fixture\n" +
			"ArmorCensus:\n" +
			"\tFlak: 52\n" +
			"\tNone: 333\n" +
			"ArmorWeights:\n" +
			"\tFlak: 0.25\n" +
			"\tNone: 0.75\n" +
			"HpByMacro:\n" +
			"\tINF: 100\n" +
			"ShieldDamageShare: 0.5\n" +
			"ShieldVersusMean: 1.25\n" +
			"MedianWeaponRange: 6000.0\n";

		[Test]
		public void CommittedFile_Loads()
		{
			var path = FindCommitted();
			var load = LoadFile(path);

			Assert.That(load.Status, Is.EqualTo(BotCensusStatus.Loaded), load.Error);
			Assert.That(load.Census.ArmorCensus.Keys.Count, Is.EqualTo(BotTargetModel.Armors.Length));
			// The file carries the 16 armours plus "Shield" (python adds it to ArmorWeights only).
			Assert.That(load.Census.ArmorWeights.Keys.Count, Is.EqualTo(BotTargetModel.Armors.Length + 1));
			Assert.That(load.Census.ArmorWeights.ContainsKey("Shield"), Is.True);
			Assert.That(load.Census.MedianWeaponRange, Is.GreaterThan(0));
		}

		[Test]
		public void ModPath_UsesExplicitMount_NotBarePath()
		{
			Assert.That(BotCensusFile.ModPath, Is.EqualTo("cameo|ai/derived/target_model.yaml"));

			// A file answered only for the bare path (top-level index miss) must read as Missing.
			var bare = BotCensusFile.Load(p => p == "ai/derived/target_model.yaml", _ => throw new InvalidOperationException("must not open"));
			Assert.That(bare.Status, Is.EqualTo(BotCensusStatus.Missing));
		}

		[Test]
		public void FixtureValues_AreParsedExactly()
		{
			var load = BotCensusFile.Load(p => p == BotCensusFile.ModPath, _ => new MemoryStream(Build(Body)));

			Assert.That(load.Status, Is.EqualTo(BotCensusStatus.Loaded), load.Error);
			Assert.That(load.Census.ArmorCensus["Flak"], Is.EqualTo(52));
			Assert.That(load.Census.ArmorWeights["Flak"], Is.EqualTo(0.25));
			Assert.That(load.Census.HpByMacro["INF"], Is.EqualTo(100L));
			Assert.That(load.Census.ShieldDamageShare, Is.EqualTo(0.5));
			Assert.That(load.Census.ShieldVersusMean, Is.EqualTo(1.25));
			Assert.That(load.Census.MedianWeaponRange, Is.EqualTo(6000.0));
		}

		[Test]
		public void MissingFile_IsMissing_AndStrictRequireThrows()
		{
			var load = BotCensusFile.Load(_ => false, _ => throw new InvalidOperationException("must not open"));

			Assert.That(load.Status, Is.EqualTo(BotCensusStatus.Missing));
			Assert.That(() => BotCensusFile.Require(load, strict: true), Throws.TypeOf<InvalidOperationException>());
		}

		[Test]
		public void MissingFile_NonStrict_GivesNeutralValues()
		{
			var load = BotCensusFile.Load(_ => false, _ => throw new InvalidOperationException("must not open"));
			var census = BotCensusFile.Require(load, strict: false);

			// The file's shape: the armors plus Shield (weight 0); the armor weights sum to 1.
			Assert.That(census.ArmorWeights.Keys.Count, Is.EqualTo(BotTargetModel.Armors.Length + 1));
			Assert.That(census.ArmorWeights["Shield"], Is.EqualTo(0.0));
			Assert.That(census.ArmorWeights.Values.Sum(), Is.EqualTo(1.0).Within(1e-9));
			// Mean Versus 100 means one shield point is one HP (ShieldHpFactor = 100 / mean = 1).
			Assert.That(census.ShieldVersusMean, Is.EqualTo(100.0));
			Assert.That(census.ShieldDamageShare, Is.EqualTo(0.0));
			Assert.That(census.MedianWeaponRange, Is.EqualTo(6000.0));
		}

		[Test]
		public void DigestMismatch_IsInvalid()
		{
			var text = Encoding.UTF8.GetString(Build(Body)).Replace("\tFlak: 52\n", "\tFlak: 53\n", StringComparison.Ordinal);
			var load = BotCensusFile.Load(p => p == BotCensusFile.ModPath, _ => new MemoryStream(Encoding.UTF8.GetBytes(text)));

			Assert.That(load.Status, Is.EqualTo(BotCensusStatus.Invalid));
			StringAssert.Contains("GeneratedFrom does not match", load.Error);
		}

		[Test]
		public void CrlfCheckout_StillLoads()
		{
			var crlf = Encoding.UTF8.GetString(Build(Body)).Replace("\n", "\r\n", StringComparison.Ordinal);
			var load = BotCensusFile.Load(p => p == BotCensusFile.ModPath, _ => new MemoryStream(Encoding.UTF8.GetBytes(crlf)));

			Assert.That(load.Status, Is.EqualTo(BotCensusStatus.Loaded), load.Error);
		}

		[Test]
		public void UnknownKey_IsInvalid()
		{
			AssertInvalid(Body + "Surprise: 1\n", "unknown key Surprise");
		}

		[Test]
		public void RepeatedKey_IsInvalid()
		{
			AssertInvalid(Body + "ShieldDamageShare: 0.1\n", "repeated key ShieldDamageShare");
		}

		[Test]
		public void DeeperIndentation_IsInvalid()
		{
			AssertInvalid(Body.Replace("\tFlak: 52\n", "\t\tFlak: 52\n", StringComparison.Ordinal), "indentation deeper than one tab");
		}

		[Test]
		public void MissingSection_IsInvalid()
		{
			var body = Body.Replace("HpByMacro:\n\tINF: 100\n", string.Empty, StringComparison.Ordinal);
			AssertInvalid(body, "a required section or key is missing");
		}

		[Test]
		public void NonFiniteNumber_IsInvalid()
		{
			AssertInvalid(Body.Replace("ShieldVersusMean: 1.25", "ShieldVersusMean: NaN", StringComparison.Ordinal), "not a finite number");
		}

		[Test]
		public void SameCensus_HasNoDifferences()
		{
			var census = BotCensusFile.Load(p => p == BotCensusFile.ModPath, _ => new MemoryStream(Build(Body))).Census;

			Assert.That(BotCensusFile.Differences(census, census), Is.Empty);
		}

		[Test]
		public void ChangedValue_IsReported()
		{
			var file = BotCensusFile.Load(p => p == BotCensusFile.ModPath, _ => new MemoryStream(Build(Body))).Census;
			var scanned = BotCensusFile.Neutral();

			Assert.That(BotCensusFile.Differences(file, scanned), Is.Not.Empty);
		}

		static void AssertInvalid(string body, string errorFragment)
		{
			var load = BotCensusFile.Load(p => p == BotCensusFile.ModPath, _ => new MemoryStream(Build(body)));

			Assert.That(load.Status, Is.EqualTo(BotCensusStatus.Invalid), body);
			StringAssert.Contains(errorFragment, load.Error);
		}

		// A valid file for any body: the GeneratedFrom line is the SHA-256 of the body, as the generator writes it.
		/// <summary>The committed census, loaded and checked from the repository. The table tests use it
		/// as their census, since the file is the only source of census values (S3).</summary>
		internal static BotCensus LoadCommitted()
		{
			var load = LoadFile(FindCommitted());
			Assert.That(load.Status, Is.EqualTo(BotCensusStatus.Loaded), load.Error);
			return load.Census;
		}

		static byte[] Build(string body)
		{
			var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
			return Encoding.UTF8.GetBytes(body + "GeneratedFrom: " + digest + "\n");
		}

		static BotCensusLoad LoadFile(string path)
		{
			return BotCensusFile.Load(p => p == BotCensusFile.ModPath && File.Exists(path), p => File.OpenRead(path));
		}

		static string FindCommitted()
		{
			var start = new DirectoryInfo(AppContext.BaseDirectory);
			for (var dir = start; dir != null; dir = dir.Parent)
			{
				var candidate = Path.Combine(dir.FullName, "mods", "cameo", "ai", "derived", "target_model.yaml");
				if (!File.Exists(candidate))
					continue;

				// While mod.yaml includes the unified balance, the census of these rules is the one generated with it.
				var manifest = Path.Combine(dir.FullName, "mods", "cameo", "mod.yaml");
				var unified = File.ReadLines(manifest).Any(l => l.StartsWith("Include: unified_balance_switch.yaml", StringComparison.Ordinal));
				return unified ? Path.Combine(Path.GetDirectoryName(candidate), "target_model_unified_balance.yaml") : candidate;
			}

			Assert.Fail("mods/cameo/ai/derived/target_model.yaml not found above the test directory");
			return null;
		}
	}
}
