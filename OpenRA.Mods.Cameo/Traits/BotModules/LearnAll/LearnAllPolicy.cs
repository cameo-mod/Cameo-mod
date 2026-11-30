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
using System.Security.Cryptography;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>How a saved policy identity compares with the one a resumed match loaded.</summary>
	public enum PolicyResume
	{
		/// <summary>Same bytes: the match resumes with the policy it was saved with.</summary>
		Exact,

		/// <summary>The save carries no identity (a save from before CP113): no claim either way.</summary>
		LegacyUnknown,

		/// <summary>The save names a policy but none loaded now (file missing or damaged): never substitute silently.</summary>
		Missing,

		/// <summary>The loaded policy differs from the saved one (the file changed under the same name).</summary>
		Mismatch,
	}

	/// <summary>
	/// CP113 (CHATGPT_BOT_CODE_PROPOSALS_13, Sonnet verify 8862A3F3): the identity of the accepted learned snapshot a match plays with. Pure and deterministic: SHA-256 of the file bytes with
	/// Windows line endings folded to LF (a checkout on either platform hashes the same), lower-case hex; no clock, no path, no randomised string hash. It is computed from the same bytes the
	/// table is parsed from, once, at load. The comparison is the only decision made from it, and it is a status for the caller (resume exact, warn, or start cold): nothing here changes a
	/// decision or writes a file.
	/// </summary>
	public static class LearnAllPolicy
	{
		/// <summary>SHA-256 of the bytes, line endings normalised, lower-case hex. A null or empty input hashes the empty sequence (a real, stable value; callers use "" for "no file").</summary>
		public static string Hash(byte[] bytes)
		{
			bytes ??= [];
			var folded = new byte[bytes.Length];
			var count = 0;
			for (var i = 0; i < bytes.Length; i++)
			{
				if (bytes[i] == (byte)'\r' && i + 1 < bytes.Length && bytes[i + 1] == (byte)'\n')
					continue;

				folded[count++] = bytes[i];
			}

			return Convert.ToHexString(SHA256.HashData(new ReadOnlySpan<byte>(folded, 0, count))).ToLowerInvariant();
		}

		/// <summary>Saved identity against the loaded one. Ordinal, case-sensitive (the hash is lower-case hex).</summary>
		public static PolicyResume ComparePolicy(string saved, string loaded) =>
			string.IsNullOrEmpty(saved) ? PolicyResume.LegacyUnknown :
			string.IsNullOrEmpty(loaded) ? PolicyResume.Missing :
			StringComparer.Ordinal.Equals(saved, loaded) ? PolicyResume.Exact : PolicyResume.Mismatch;
	}
}
