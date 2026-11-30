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
		/// <summary>"loaded", "missing" (no file, empty table) or "error" (any failure, empty table).</summary>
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
	}

	/// <summary>
	/// The one snapshot load, with every filesystem step injected so the failure paths are testable without a world. FAIL CLOSED: path resolution, the existence check, the open, the read and the
	/// parse all run inside one guard, so any failure (a null or invalid path, a package error, a damaged file) yields the empty neutral table with status "error" and never throws out of the caller
	/// (LearnAllBotModule.Created runs for every player actor, so a throw would abort the world load). A missing file is not an error: empty table, status "missing". The bytes are read once, hashed
	/// (CP113) and parsed from memory, so the identity and the table are the same bytes. No clock, no logging, no write.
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
						return new LearnLoadResult("loaded", LearnAllSnapshot.Parse(MiniYaml.FromStream(text, sourceName)), hash);
				}
			}
			catch (Exception)
			{
				return new LearnLoadResult("error", new LearnTable(), "");
			}
		}
	}
}
