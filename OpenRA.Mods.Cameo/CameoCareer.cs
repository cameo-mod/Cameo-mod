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
using System.Threading;

namespace OpenRA.Mods.Cameo
{
	public sealed class CareerMatchRecord
	{
		public string RecordedUtc = "";
		public string Outcome = "";
		public string Faction = "";
		public string GameUid = "";
		public string MapUid = "";
		public string MapTitle = "";
		public string ModVersion = "";
		public int DurationTicks;
		public int GameTimestep;
		public int UnitsKilled;
		public int BuildingsKilled;
		public int UnitsLost;
		public int BuildingsLost;
		public long ResourcesEarned;
		public long ResourcesSpent;
		public long EnemyAssetsDestroyed;
		public long AssetsOwned;
	}

	public sealed class CameoCareerProfile
	{
		public int SchemaVersion;
		public string CareerId = "";
		public string CreatedUtc = "";
		public string LastUpdatedUtc = "";
		public readonly Dictionary<string, FactionStatistics> LegacyTotals = new(StringComparer.Ordinal);
		public readonly Dictionary<string, CareerMatchRecord> Matches = new(StringComparer.Ordinal);
	}

	public enum CameoCareerLoadStatus
	{
		Missing,
		Loaded,
		RecoveredFromBackup,
		UnsupportedFutureVersion,
		Invalid
	}

	public enum CameoCareerAppendResult
	{
		Appended,
		AlreadyPresent,
		RetryableFailure,
		ReadOnly
	}

	internal interface ICameoCareerAppender
	{
		CameoCareerAppendResult Append(string recordId, CareerMatchRecord match);
	}

	internal sealed class PendingCameoCareerMatch
	{
		readonly ICameoCareerAppender appender;
		readonly string recordId;
		readonly CareerMatchRecord match;

		public bool IsTerminal { get; private set; }

		public PendingCameoCareerMatch(ICameoCareerAppender appender, string recordId, CareerMatchRecord match)
		{
			this.appender = appender;
			this.recordId = recordId;
			this.match = match;
		}

		public CameoCareerAppendResult TryAppend()
		{
			if (IsTerminal)
				return CameoCareerAppendResult.AlreadyPresent;

			var result = appender.Append(recordId, match);
			IsTerminal = result is CameoCareerAppendResult.Appended or
				CameoCareerAppendResult.AlreadyPresent or CameoCareerAppendResult.ReadOnly;
			return result;
		}
	}

	public sealed class CameoCareerLoadResult
	{
		public readonly CameoCareerProfile Profile;
		public readonly CameoCareerLoadStatus Status;
		public readonly string Error;

		public bool CanWrite => Status != CameoCareerLoadStatus.UnsupportedFutureVersion &&
			Status != CameoCareerLoadStatus.Invalid;

		public CameoCareerLoadResult(CameoCareerProfile profile, CameoCareerLoadStatus status, string error = null)
		{
			Profile = profile;
			Status = status;
			Error = error;
		}
	}

	// Owns the durable, release-independent Cameo career file. The schema gate prevents an older
	// build from rewriting a career created by a newer build that it cannot understand.
	public sealed class CameoCareerRepository : ICameoCareerAppender
	{
		// Repeating error lines (the save retry loop and each Statistics-window open) are written once per process.
		static readonly System.Collections.Generic.HashSet<string> LoggedOnce = new();

		static void LogOnce(string key, string message)
		{
			lock (LoggedOnce)
			{
				if (!LoggedOnce.Add(key))
					return;
			}

			Log.Write("debug", message);
		}

		public const int CurrentSchemaVersion = 2;
		public const string CareerFileName = "cameo-career.yaml";
		public const string LegacyFileName = "cameo-statistics.yaml";

		readonly string filePath;
		readonly string backupPath;
		readonly string legacyPath;
		readonly string mutexName;
		readonly TimeSpan lockTimeout;
		readonly Action beforeSave;

		public CameoCareerRepository(string supportDirectory)
			: this(supportDirectory, TimeSpan.FromMilliseconds(100), null) { }

		internal CameoCareerRepository(string supportDirectory, TimeSpan lockTimeout, Action beforeSave)
		{
			filePath = Path.Combine(supportDirectory, CareerFileName);
			backupPath = filePath + ".bak";
			legacyPath = Path.Combine(supportDirectory, LegacyFileName);
			this.lockTimeout = lockTimeout;
			this.beforeSave = beforeSave;

			var canonicalPath = Path.GetFullPath(filePath);
			if (OperatingSystem.IsWindows())
				canonicalPath = canonicalPath.ToUpperInvariant();
			mutexName = "OpenRA-CameoCareer-" + Convert.ToHexString(
				SHA256.HashData(Encoding.UTF8.GetBytes(canonicalPath)));
		}

		public CameoCareerLoadResult Load()
		{
			// A missing primary is not, by itself, a first launch: the backup may hold the only copy of the career.
			if (IsConfirmedAbsent(filePath))
				return LoadBackupWithoutPrimary();

			try
			{
				return Parse(filePath, CameoCareerLoadStatus.Loaded);
			}
			catch (Exception primaryError)
			{
				LogOnce("R14", $"Unable to load Cameo career '{filePath}': {primaryError}");
				if (File.Exists(backupPath))
				{
					try
					{
						return Parse(backupPath, CameoCareerLoadStatus.RecoveredFromBackup);
					}
					catch (Exception backupError)
					{
						LogOnce("R15", $"Unable to load Cameo career backup '{backupPath}': {backupError}");
						return new CameoCareerLoadResult(NewProfile(), CameoCareerLoadStatus.Invalid,
							$"Primary: {primaryError.Message}; Backup: {backupError.Message}");
					}
				}

				return new CameoCareerLoadResult(NewProfile(), CameoCareerLoadStatus.Invalid, primaryError.Message);
			}
		}

		public CameoCareerLoadResult LoadOrImportLegacy()
		{
			if (!TryEnterLock(out var mutex))
			{
				LogOnce("R16", $"Timed out waiting to import Cameo career '{filePath}'.");
				return Load();
			}

			try
			{
				return LoadOrImportLegacyUnlocked();
			}
			finally
			{
				ReleaseLock(mutex);
			}
		}

		CameoCareerLoadResult LoadOrImportLegacyUnlocked()
		{
			var loaded = Load();
			if (loaded.Status != CameoCareerLoadStatus.Missing || !File.Exists(legacyPath))
				return loaded;

			try
			{
				foreach (var node in MiniYaml.FromFile(legacyPath, false))
				{
					if (!string.IsNullOrEmpty(node.Key))
						loaded.Profile.LegacyTotals[node.Key] = FieldLoader.Load<FactionStatistics>(node.Value);
				}

				if (loaded.Profile.LegacyTotals.Count == 0)
					return loaded;

				SaveUnlocked(loaded.Profile);
				Log.Write("debug", $"Imported legacy Cameo statistics from '{legacyPath}'.");
				return new CameoCareerLoadResult(loaded.Profile, CameoCareerLoadStatus.Loaded);
			}
			catch (Exception e)
			{
				LogOnce("R18", $"Unable to import legacy Cameo statistics '{legacyPath}': {e}");
				return loaded;
			}
		}

		public CameoCareerAppendResult Append(string recordId, CareerMatchRecord match)
		{
			if (string.IsNullOrEmpty(recordId) || match == null)
				return CameoCareerAppendResult.ReadOnly;

			if (!TryEnterLock(out var mutex))
			{
				LogOnce("R19", $"Timed out waiting to append match '{recordId}' to Cameo career '{filePath}'.");
				return CameoCareerAppendResult.RetryableFailure;
			}

			try
			{
				return AppendUnlocked(recordId, match);
			}
			finally
			{
				ReleaseLock(mutex);
			}
		}

		CameoCareerAppendResult AppendUnlocked(string recordId, CareerMatchRecord match)
		{
			// Reload only after taking the cross-process lock: the whole read-modify-write is one transaction.
			var loaded = LoadOrImportLegacyUnlocked();
			if (!loaded.CanWrite)
			{
				Log.Write("debug", $"Cameo career is read-only ({loaded.Status}); match '{recordId}' was not recorded.");
				return CameoCareerAppendResult.ReadOnly;
			}

			if (loaded.Profile.Matches.ContainsKey(recordId))
				return CameoCareerAppendResult.AlreadyPresent;

			try
			{
				if (loaded.Status == CameoCareerLoadStatus.RecoveredFromBackup)
					PreserveInvalidPrimary();

				loaded.Profile.Matches.Add(recordId, match);
				SaveUnlocked(loaded.Profile);
				return CameoCareerAppendResult.Appended;
			}
			catch (Exception e)
			{
				LogOnce("R21", $"Unable to append match '{recordId}' to Cameo career '{filePath}': {e}");
				return CameoCareerAppendResult.RetryableFailure;
			}
		}

		public void Save(CameoCareerProfile profile)
		{
			if (!TryEnterLock(out var mutex))
				throw new IOException($"Timed out waiting to save Cameo career '{filePath}'.");

			try
			{
				SaveUnlocked(profile);
			}
			finally
			{
				ReleaseLock(mutex);
			}
		}

		void SaveUnlocked(CameoCareerProfile profile)
		{
			if (profile.SchemaVersion != CurrentSchemaVersion)
				throw new InvalidOperationException(
					$"Refusing to write Cameo career schema {profile.SchemaVersion}; supported schema is {CurrentSchemaVersion}.");

			Directory.CreateDirectory(Path.GetDirectoryName(filePath));
			profile.LastUpdatedUtc = UtcNow();
			var temporaryPath = filePath + ".tmp-" + Guid.NewGuid().ToString("N");

			try
			{
				beforeSave?.Invoke();
				Serialize(profile).WriteToFile(temporaryPath);
				if (IsConfirmedAbsent(filePath))
				{
					// Recovery save: the backup is the only valid copy until the new primary is in place, so the primary
					// is installed by one atomic rename and only then is the backup swapped for the same content.
					File.Move(temporaryPath, filePath);
					ReplaceBackupWithPrimary();
				}
				else if (PrimaryIsLoadable())
					File.Replace(temporaryPath, filePath, backupPath, true);
				else
				{
					// An unreadable or unsupported primary is set aside first; it never replaces the backup.
					PreserveInvalidPrimary();
					File.Move(temporaryPath, filePath);
				}
			}
			finally
			{
				if (File.Exists(temporaryPath))
					File.Delete(temporaryPath);
			}
		}

		bool TryEnterLock(out Mutex mutex)
		{
			mutex = null;
			try
			{
				mutex = new Mutex(false, mutexName);
				if (mutex.WaitOne(lockTimeout))
					return true;
			}
			catch (AbandonedMutexException)
			{
				return true;
			}
			catch (Exception e)
			{
				mutex?.Dispose();
				mutex = null;
				LogOnce("R22", $"Unable to acquire Cameo career lock '{mutexName}': {e}");
				return false;
			}

			mutex.Dispose();
			mutex = null;
			return false;
		}

		static void ReleaseLock(Mutex mutex)
		{
			try
			{
				mutex.ReleaseMutex();
			}
			finally
			{
				mutex.Dispose();
			}
		}

		CameoCareerLoadResult Parse(string path, CameoCareerLoadStatus successStatus)
		{
			var yaml = MiniYaml.FromFile(path, false).ToList();
			var versionNode = yaml.FirstOrDefault(n => n.Key == "SchemaVersion") ??
				throw new InvalidDataException("The Cameo career has no SchemaVersion.");
			if (!int.TryParse(versionNode.Value.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var version))
				throw new InvalidDataException($"Invalid Cameo career SchemaVersion '{versionNode.Value.Value}'.");

			if (version > CurrentSchemaVersion)
			{
				LogOnce("R23", $"Cameo career '{path}' uses future schema {version}; opening read-only.");
				return new CameoCareerLoadResult(new CameoCareerProfile { SchemaVersion = version },
					CameoCareerLoadStatus.UnsupportedFutureVersion);
			}
			if (version < 1)
				throw new InvalidDataException($"Unsupported Cameo career SchemaVersion '{version}'.");

			var profile = new CameoCareerProfile
			{
				// Older schemas are upgraded in memory and written back on the next successful append.
				SchemaVersion = CurrentSchemaVersion,
				CareerId = Value(yaml, "CareerId"),
				CreatedUtc = Value(yaml, "CreatedUtc"),
				LastUpdatedUtc = Value(yaml, "LastUpdatedUtc")
			};

			if (string.IsNullOrEmpty(profile.CareerId))
				throw new InvalidDataException("The Cameo career has no CareerId.");

			var legacy = yaml.FirstOrDefault(n => n.Key == "LegacyTotals");
			if (legacy != null)
				foreach (var node in legacy.Value.Nodes)
					profile.LegacyTotals[node.Key] = FieldLoader.Load<FactionStatistics>(node.Value);

			var matches = yaml.FirstOrDefault(n => n.Key == "Matches");
			if (matches != null)
				foreach (var node in matches.Value.Nodes)
					profile.Matches[node.Key] = FieldLoader.Load<CareerMatchRecord>(node.Value);

			return new CameoCareerLoadResult(profile, successStatus);
		}

		static IEnumerable<MiniYamlNode> Serialize(CameoCareerProfile profile)
		{
			yield return new MiniYamlNode("SchemaVersion", profile.SchemaVersion.ToString(CultureInfo.InvariantCulture));
			yield return new MiniYamlNode("CareerId", profile.CareerId);
			yield return new MiniYamlNode("CreatedUtc", profile.CreatedUtc);
			yield return new MiniYamlNode("LastUpdatedUtc", profile.LastUpdatedUtc);
			yield return new MiniYamlNode("LegacyTotals", "", profile.LegacyTotals
				.OrderBy(kv => kv.Key, StringComparer.Ordinal)
				.Select(kv => new MiniYamlNode(kv.Key, FieldSaver.Save(kv.Value))));
			yield return new MiniYamlNode("Matches", "", profile.Matches
				.OrderBy(kv => kv.Key, StringComparer.Ordinal)
				.Select(kv => new MiniYamlNode(kv.Key, FieldSaver.Save(kv.Value))));
		}

		static string Value(IEnumerable<MiniYamlNode> yaml, string key)
		{
			return yaml.FirstOrDefault(n => n.Key == key)?.Value.Value ?? "";
		}

		static CameoCareerProfile NewProfile()
		{
			var now = UtcNow();
			return new CameoCareerProfile
			{
				SchemaVersion = CurrentSchemaVersion,
				CareerId = Guid.NewGuid().ToString("D"),
				CreatedUtc = now,
				LastUpdatedUtc = now
			};
		}

		// The primary is confirmed absent. The backup is then recovered exactly as a corrupt primary is (same CareerId and
		// history, same read-only states). Only a backup that is confirmed absent too is a true first launch.
		CameoCareerLoadResult LoadBackupWithoutPrimary()
		{
			if (IsConfirmedAbsent(backupPath))
				return new CameoCareerLoadResult(NewProfile(), CameoCareerLoadStatus.Missing);

			LogOnce("R24", $"Cameo career '{filePath}' is missing; loading its backup '{backupPath}'.");
			try
			{
				return Parse(backupPath, CameoCareerLoadStatus.RecoveredFromBackup);
			}
			catch (Exception backupError)
			{
				LogOnce("R15", $"Unable to load Cameo career backup '{backupPath}': {backupError}");
				return new CameoCareerLoadResult(NewProfile(), CameoCareerLoadStatus.Invalid,
					$"Primary: missing; Backup: {backupError.Message}");
			}
		}

		// True only when the OS confirms the file does not exist. File.Exists also returns false on access and sharing
		// failures, and those must never be read as absence: that would start a fresh career over an existing one.
		static bool IsConfirmedAbsent(string path)
		{
			try
			{
				using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
				return false;
			}
			catch (FileNotFoundException)
			{
				return true;
			}
			catch (DirectoryNotFoundException)
			{
				return true;
			}
			catch (Exception)
			{
				return false;
			}
		}

		// Only a primary that parses as the current schema is a valid copy that may be replaced in place.
		bool PrimaryIsLoadable()
		{
			try
			{
				return Parse(filePath, CameoCareerLoadStatus.Loaded).Status == CameoCareerLoadStatus.Loaded;
			}
			catch (Exception)
			{
				return false;
			}
		}

		// Brings the backup up to the freshly installed primary with an atomic replace, so the backup is never half-written.
		// Called only after the primary was installed, so the backup is never replaced while it is the only valid copy.
		void ReplaceBackupWithPrimary()
		{
			if (!File.Exists(backupPath))
				return;

			var backupTemporary = backupPath + ".tmp-" + Guid.NewGuid().ToString("N");
			try
			{
				File.Copy(filePath, backupTemporary);
				File.Replace(backupTemporary, backupPath, null);
			}
			finally
			{
				if (File.Exists(backupTemporary))
					File.Delete(backupTemporary);
			}
		}

		void PreserveInvalidPrimary()
		{
			if (!File.Exists(filePath))
				return;

			var suffix = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
			var preservedPath = filePath + ".invalid-" + suffix;
			var counter = 1;
			while (File.Exists(preservedPath))
				preservedPath = filePath + ".invalid-" + suffix + "-" + counter++;

			File.Move(filePath, preservedPath);
			Log.Write("debug", $"Preserved invalid Cameo career as '{preservedPath}'.");
		}

		static string UtcNow()
		{
			return DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
		}
	}
}
