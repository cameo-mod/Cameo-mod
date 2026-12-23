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

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>The outcome of one snapshot load: the table, how it ended and the identity of the bytes it was parsed from.</summary>
	public readonly struct LearnLoadResult
	{
		/// <summary>"loaded", "missing" (no file, empty table) or "error" (any failure or an unreadable snapshot, empty table).</summary>
		public readonly string Status;
		public readonly LearnTable Table;

		/// <summary>CP113 identity of the loaded bytes; "" unless Status is "loaded".</summary>
		public readonly string PolicyHash;

		public LearnLoadResult(string status, LearnTable table, string policyHash)
		{
			Status = status;
			Table = table;
			PolicyHash = policyHash;
		}

#if CAMEO_DEV_LOGGING
		public readonly string SnapshotSha256;

		public LearnLoadResult(string status, LearnTable table, string policyHash, byte[] raw)
			: this(status, table, policyHash)
		{
			SnapshotSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw)).ToLowerInvariant();
		}
#endif
	}

	/// <summary>
	/// The one snapshot load, with every filesystem step injected so the failure paths are testable without a world. FAIL CLOSED: path resolution, the existence check, the open, the read and the
	/// parse all run inside one guard, so any failure (a null or invalid path, a package error, a damaged file) yields the empty neutral table with status "error" and never throws out of the caller
	/// (LearnAllBotModule.Created runs for every player actor, so a throw would abort the world load). A missing file is not an error: empty table, status "missing". The bytes are read once, hashed
	/// (CP113) and parsed from memory, so the identity and the table are the same bytes. LEARN_COUNCIL step 1 (Parse rule): bytes that parse but are UNREADABLE as a snapshot (a foreign
	/// root, a missing or non-integer Version, a Version below 1; <see cref="LearnAllSnapshot.TryParse"/>) are status "error" with the empty table and no identity, exactly as a failure;
	/// a newer Version loads its known entries. No clock and no write; in a DEV build every "error" adds one LEARN-SNAPSHOT-ERROR debug row (LC2-Q5), a release build compiles it out.
	/// </summary>
	public static class LearnAllLoader
	{
		public static LearnLoadResult Load(Func<string> resolvePath, Func<string, bool> exists, Func<string, Stream> open, string sourceName)
		{
			try
			{
				var path = resolvePath();
				if (!exists(path))
					return new LearnLoadResult("missing", new LearnTable(), "");

				using (var stream = open(path))
				using (var buffer = new MemoryStream())
				{
					stream.CopyTo(buffer);
					var bytes = buffer.ToArray();
					var hash = LearnAllPolicy.Hash(bytes);
					using (var text = new MemoryStream(bytes))
					{
						if (LearnAllSnapshot.TryParse(MiniYaml.FromStream(text, sourceName), out var table, out var reason))
#if CAMEO_DEV_LOGGING
							return new LearnLoadResult("loaded", table, hash, bytes);
#else
							return new LearnLoadResult("loaded", table, hash);
#endif

						NoteError(sourceName, reason);
						return new LearnLoadResult("error", new LearnTable(), "");
					}
				}
			}
			catch (Exception e)
			{
				NoteError(sourceName, e.GetType().Name);
				return new LearnLoadResult("error", new LearnTable(), "");
			}
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		internal static void NoteLegacyKnobs(string rows)
		{
#if CAMEO_DEV_LOGGING
			Log.Write("debug", "LEARN-SNAPSHOT-LEGACY-KNOBS " + rows.Replace("\r", "\\r").Replace("\n", "\\n"));
#endif
		}

		/// <summary>LC2-Q5, DEV only: one debug row per snapshot load that ends in status "error", with the reason. A release build compiles the call away (Conditional) and the body out (#if).</summary>
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		static void NoteError(string sourceName, string reason)
		{
#if CAMEO_DEV_LOGGING
			Log.Write("debug", "LEARN-SNAPSHOT-ERROR source=" + sourceName + " reason=" + reason);
#endif
		}
	}
}
