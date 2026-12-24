// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace OpenRA.Mods.Cameo.Traits
{
	internal static class LearnRangeDev
	{
		static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

		// The match writer submits one indivisible append. A foreign append, a short write
		// or a torn tail must fail closed instead of searching backwards for another match.
		internal static (long Offset, long Bytes, int Rows, string Hash) Verify(string path, string expected, bool exclusive)
		{
			var bytes = Encoding.UTF8.GetBytes(expected);
			using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			var offset = stream.Length - bytes.Length;
			if (offset < 0 || (exclusive && offset != 0) || bytes.Length == 0 || bytes[^1] != 10)
				throw new InvalidDataException();

			if (offset > 0)
			{
				stream.Position = offset - 1;
				if (stream.ReadByte() != 10)
					throw new InvalidDataException();
			}

			var data = new byte[bytes.Length];
			stream.ReadExactly(data);
			if (!bytes.AsSpan().SequenceEqual(data))
				throw new InvalidDataException();

			return (offset, bytes.Length, data.Count(b => b == 10), Hash(data));
		}
	}
}
