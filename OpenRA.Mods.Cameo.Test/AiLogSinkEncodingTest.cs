#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class AiLogSinkEncodingTest
	{
		[Test]
		public void BothEncodingPathsAppendOnlyTheExpectedUtf8Bytes()
		{
			using var file = new TemporaryLogFile();
			var small = "é \U0001F600 \uD800\n";
			var large = new string('界', 16 * 1024) + "\n";
			var mutex = "CameoLogEncoding-" + Guid.NewGuid().ToString("N");

			foreach (var text in new[] { small, large, "tail\n" })
				Assert.That(AiLogWriteQueue.FileSink(new AiLogWriteRequest(file.Path, mutex, text, 0), out _),
					Is.EqualTo(AiLogAppendResult.Appended));

			Assert.That(File.ReadAllBytes(file.Path), Is.EqualTo(new UTF8Encoding(false).GetBytes(small + large + "tail\n")));
		}

		sealed class TemporaryLogFile : IDisposable
		{
			public string Path { get; } = System.IO.Path.GetTempFileName();

			public void Dispose() => File.Delete(Path);
		}
	}
}
