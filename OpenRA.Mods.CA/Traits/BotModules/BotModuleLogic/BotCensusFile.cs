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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public enum BotCensusStatus { Loaded, Missing, Invalid }

	/// <summary>The bot census values, in the shape of the generated file.</summary>
	public sealed class BotCensus
	{
		public IReadOnlyDictionary<string, int> ArmorCensus { get; }
		public IReadOnlyDictionary<string, double> ArmorWeights { get; }
		public double ShieldDamageShare { get; }
		public double ShieldVersusMean { get; }
		public IReadOnlyDictionary<string, long> HpByMacro { get; }
		public double MedianWeaponRange { get; }

		public BotCensus(
			IReadOnlyDictionary<string, int> armorCensus,
			IReadOnlyDictionary<string, double> armorWeights,
			double shieldDamageShare,
			double shieldVersusMean,
			IReadOnlyDictionary<string, long> hpByMacro,
			double medianWeaponRange)
		{
			ArmorCensus = armorCensus;
			ArmorWeights = armorWeights;
			ShieldDamageShare = shieldDamageShare;
			ShieldVersusMean = shieldVersusMean;
			HpByMacro = hpByMacro;
			MedianWeaponRange = medianWeaponRange;
		}
	}

	public sealed class BotCensusLoad
	{
		public BotCensusStatus Status { get; }
		public BotCensus Census { get; }
		public string Error { get; }

		public BotCensusLoad(BotCensusStatus status, BotCensus census, string error)
		{
			Status = status;
			Census = census;
			Error = error ?? "";
		}
	}

	/// <summary>A world trait whose rules change the numbers the census counts, and the census file that belongs to them.</summary>
	public interface IBotCensusSourceInfo : ITraitInfoInterface
	{
		string BotCensusPath { get; }
	}

	/// <summary>
	/// CENSUS-ONE-SOURCE-01 S2: the bot census as python generated it
	/// (<c>mods/cameo/ai/derived/target_model.yaml</c>, written by
	/// <c>tools/balance/extract_stats.py</c> from <c>tools/balance/census_document.py</c>).
	///
	/// The loader reads the file through the mod file system (no repo root), checks the
	/// <c>GeneratedFrom</c> digest of the body, and parses only the exact subset the
	/// generator writes. It never throws out of <see cref="Load"/>. <see cref="Require"/>
	/// decides what a bad file means: DEV and tests fail hard; a release build uses
	/// neutral values and writes one warning.
	///
	/// S3: the file is the only source of every census value (BotTargetModel reads it). The ruleset
	/// scan survives only as the DEV drift check: in DEV the file is compared with the scan and any
	/// difference is one log row.
	/// </summary>
	public static class BotCensusFile
	{
		/// <summary>Explicit mount form "&lt;mod id&gt;|path" (as mod.yaml mounts its own content).
		/// A bare path is answered only from the top-level folder index, so it reads as missing.</summary>
		public const string ModPath = "cameo|ai/derived/target_model.yaml";

		/// <summary>Tolerance for the DEV comparison of doubles against the scan.</summary>
		public const double Tolerance = 1e-6;

		const string GeneratedFromKey = "GeneratedFrom";
		const string ArmorCensusKey = "ArmorCensus";
		const string ArmorWeightsKey = "ArmorWeights";
		const string HpByMacroKey = "HpByMacro";
		const string ShieldDamageShareKey = "ShieldDamageShare";
		const string ShieldVersusMeanKey = "ShieldVersusMean";
		const string MedianWeaponRangeKey = "MedianWeaponRange";

		static readonly string[] SectionKeys = { ArmorCensusKey, ArmorWeightsKey, HpByMacroKey };
		static readonly string[] ScalarKeys = { ShieldDamageShareKey, ShieldVersusMeanKey, MedianWeaponRangeKey };

		static readonly object WarnLock = new();
		static bool warned;

		/// <summary>
		/// Read and check the file. Never throws: any failure is reported in the result.
		/// </summary>
		public static BotCensusLoad Load(Func<string, bool> exists, Func<string, Stream> open, string path = ModPath)
		{
			try
			{
				if (!exists(path))
					return new BotCensusLoad(BotCensusStatus.Missing, null, "file not found");

				using (var stream = open(path))
				using (var buffer = new MemoryStream())
				{
					stream.CopyTo(buffer);
					return Parse(buffer.ToArray());
				}
			}
			catch (Exception e)
			{
				return new BotCensusLoad(BotCensusStatus.Invalid, null, e.Message);
			}
		}

		/// <summary>
		/// DEV and tests (strict) get an exception for anything but a loaded file. A release
		/// build gets neutral values and one warning per process.
		/// </summary>
		public static BotCensus Require(BotCensusLoad load, bool strict)
		{
			if (load.Status == BotCensusStatus.Loaded)
				return load.Census;

			var message = $"bot census {load.Status.ToString().ToLowerInvariant()} at {ModPath}: {load.Error}";
			if (strict)
				throw new InvalidOperationException(message);

			lock (WarnLock)
			{
				if (!warned)
				{
					warned = true;
					Log.Write("debug", $"WARNING: {message}; using neutral census values");
				}
			}

			return Neutral();
		}

		/// <summary>
		/// Neutral values for a release build without a valid file, in the file's shape: equal armor
		/// weights over the armors, Shield weight 0, no shield share, shield mean 100 (one shield point
		/// counts as one HP, so ShieldHpFactor is 1), zero HP per macro (no effect on any consumer:
		/// HpByMacro feeds only the DEV parity read), the python default range.
		/// </summary>
		public static BotCensus Neutral()
		{
			var weights = new Dictionary<string, double>(StringComparer.Ordinal);
			foreach (var armor in BotTargetModel.Armors)
				weights[armor] = 1.0 / BotTargetModel.Armors.Length;
			weights["Shield"] = 0.0;

			var hp = new Dictionary<string, long>(StringComparer.Ordinal);
			foreach (var macro in BotTargetModel.ArmorMacro.Values.Distinct(StringComparer.Ordinal))
				hp[macro] = 0;

			return new BotCensus(
				new Dictionary<string, int>(StringComparer.Ordinal),
				weights,
				0.0,
				100.0,
				hp,
				6000.0);
		}

		/// <summary>The differences between a file census and the scanned one (empty when they agree).</summary>
		public static IReadOnlyList<string> Differences(BotCensus file, BotCensus scanned)
		{
			var diffs = new List<string>();

			CompareKeys("ArmorCensus", file.ArmorCensus.Keys, scanned.ArmorCensus.Keys, diffs);
			foreach (var kv in file.ArmorCensus)
				if (scanned.ArmorCensus.TryGetValue(kv.Key, out var v) && v != kv.Value)
					diffs.Add($"ArmorCensus[{kv.Key}] file {kv.Value} scan {v}");

			CompareKeys("ArmorWeights", file.ArmorWeights.Keys, scanned.ArmorWeights.Keys, diffs);
			foreach (var kv in file.ArmorWeights)
				if (scanned.ArmorWeights.TryGetValue(kv.Key, out var v) && Math.Abs(kv.Value - v) > Tolerance)
					diffs.Add($"ArmorWeights[{kv.Key}] file {kv.Value} scan {v}");

			CompareKeys("HpByMacro", file.HpByMacro.Keys, scanned.HpByMacro.Keys, diffs);
			foreach (var kv in file.HpByMacro)
				if (scanned.HpByMacro.TryGetValue(kv.Key, out var v) && v != kv.Value)
					diffs.Add($"HpByMacro[{kv.Key}] file {kv.Value} scan {v}");

			CompareScalar(ShieldDamageShareKey, file.ShieldDamageShare, scanned.ShieldDamageShare, diffs);
			CompareScalar(ShieldVersusMeanKey, file.ShieldVersusMean, scanned.ShieldVersusMean, diffs);
			CompareScalar(MedianWeaponRangeKey, file.MedianWeaponRange, scanned.MedianWeaponRange, diffs);

			return diffs;
		}

		/// <summary>DEV only: one log row when the file and the scan disagree.</summary>
		public static void LogDifferences(BotCensus file, BotCensus scanned)
		{
			var diffs = Differences(file, scanned);
			if (diffs.Count == 0)
				return;

			Log.Write("debug", $"bot census file differs from the scan ({diffs.Count}): {string.Join("; ", diffs.Take(20))}");
		}

		static void CompareKeys(string name, IEnumerable<string> file, IEnumerable<string> scanned, List<string> diffs)
		{
			var f = new HashSet<string>(file, StringComparer.Ordinal);
			var s = new HashSet<string>(scanned, StringComparer.Ordinal);
			foreach (var key in f.Where(k => !s.Contains(k)).OrderBy(k => k, StringComparer.Ordinal))
				diffs.Add($"{name}[{key}] only in the file");
			foreach (var key in s.Where(k => !f.Contains(k)).OrderBy(k => k, StringComparer.Ordinal))
				diffs.Add($"{name}[{key}] only in the scan");
		}

		static void CompareScalar(string name, double file, double scanned, List<string> diffs)
		{
			if (Math.Abs(file - scanned) > Tolerance)
				diffs.Add($"{name} file {file.ToString("R", CultureInfo.InvariantCulture)} scan {scanned.ToString("R", CultureInfo.InvariantCulture)}");
		}

		/// <summary>
		/// Pure parse of the exact generator subset. Any deviation (a tab level, an unknown or
		/// repeated key, a missing section, a bad number, a digest mismatch) is Invalid.
		/// CRLF is normalised to LF before the digest is taken, so a checkout with CRLF still passes.
		/// </summary>
		internal static BotCensusLoad Parse(byte[] bytes)
		{
			string text;
			try
			{
				text = new UTF8Encoding(false, true).GetString(bytes);
			}
			catch (DecoderFallbackException e)
			{
				return Invalid(e.Message);
			}

			text = text.Replace("\r\n", "\n", StringComparison.Ordinal);

			var marker = "\n" + GeneratedFromKey + ": ";
			var at = text.LastIndexOf(marker, StringComparison.Ordinal);
			if (at < 0)
				return Invalid("no GeneratedFrom line");

			var body = text.Substring(0, at + 1);
			var digest = text.Substring(at + marker.Length).Trim();
			if (digest.Length == 0 || digest.Contains('\n'))
				return Invalid("GeneratedFrom is not a single value");

			var actual = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
			if (!string.Equals(actual, digest, StringComparison.Ordinal))
				return Invalid("GeneratedFrom does not match the body");

			var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
			var scalars = new Dictionary<string, string>(StringComparer.Ordinal);
			string current = null;

			// The body ends with "\n", so the last split element is the empty tail; no other blank line is allowed.
			var lines = body.Split('\n');
			for (var index = 0; index < lines.Length; index++)
			{
				var line = lines[index];
				if (line.Length == 0)
				{
					if (index == lines.Length - 1)
						break;
					return Invalid("blank line in the body");
				}

				if (line[0] == '#')
					continue;

				if (line[0] == '\t')
				{
					if (line.Length > 1 && line[1] == '\t')
						return Invalid("indentation deeper than one tab");
					if (current == null)
						return Invalid("indented line outside a section");

					if (!TrySplit(line.Substring(1), out var key, out var value))
						return Invalid($"bad section entry: {line}");
					if (sections[current].ContainsKey(key))
						return Invalid($"repeated key {current}.{key}");
					sections[current][key] = value;
					continue;
				}

				if (line.EndsWith(":", StringComparison.Ordinal))
				{
					var name = line.Substring(0, line.Length - 1);
					if (!SectionKeys.Contains(name))
						return Invalid($"unknown section {name}");
					if (sections.ContainsKey(name))
						return Invalid($"repeated section {name}");
					sections[name] = new Dictionary<string, string>(StringComparer.Ordinal);
					current = name;
					continue;
				}

				current = null;
				if (!TrySplit(line, out var scalarKey, out var scalarValue))
					return Invalid($"bad line: {line}");
				if (!ScalarKeys.Contains(scalarKey))
					return Invalid($"unknown key {scalarKey}");
				if (scalars.ContainsKey(scalarKey))
					return Invalid($"repeated key {scalarKey}");
				scalars[scalarKey] = scalarValue;
			}

			if (sections.Count != SectionKeys.Length || scalars.Count != ScalarKeys.Length)
				return Invalid("a required section or key is missing");

			try
			{
				var census = new Dictionary<string, int>(StringComparer.Ordinal);
				foreach (var kv in sections[ArmorCensusKey])
					census[kv.Key] = int.Parse(kv.Value, NumberStyles.Integer, CultureInfo.InvariantCulture);

				var weights = new Dictionary<string, double>(StringComparer.Ordinal);
				foreach (var kv in sections[ArmorWeightsKey])
					weights[kv.Key] = ParseFinite(kv.Value);

				var hp = new Dictionary<string, long>(StringComparer.Ordinal);
				foreach (var kv in sections[HpByMacroKey])
					hp[kv.Key] = long.Parse(kv.Value, NumberStyles.Integer, CultureInfo.InvariantCulture);

				var parsed = new BotCensus(
					census,
					weights,
					ParseFinite(scalars[ShieldDamageShareKey]),
					ParseFinite(scalars[ShieldVersusMeanKey]),
					hp,
					ParseFinite(scalars[MedianWeaponRangeKey]));

				return new BotCensusLoad(BotCensusStatus.Loaded, parsed, "");
			}
			catch (FormatException e)
			{
				return Invalid(e.Message);
			}
			catch (OverflowException e)
			{
				return Invalid(e.Message);
			}
		}

		static bool TrySplit(string line, out string key, out string value)
		{
			key = null;
			value = null;
			var sep = line.IndexOf(": ", StringComparison.Ordinal);
			if (sep <= 0)
				return false;

			key = line.Substring(0, sep);
			value = line.Substring(sep + 2);
			return key.IndexOf(':') < 0 && key.IndexOf('\t') < 0 && value.Length > 0;
		}

		static double ParseFinite(string raw)
		{
			var value = double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture);
			if (!double.IsFinite(value))
				throw new FormatException($"not a finite number: {raw}");
			return value;
		}

		static BotCensusLoad Invalid(string error) => new BotCensusLoad(BotCensusStatus.Invalid, null, error);
	}
}
