#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;

namespace OpenRA.Mods.Cameo.Traits
{
	/// <summary>
	/// BDL-COMPLETE-01: the release-safe file writer of the bot decision log. The simulation thread only enqueues one text batch per tick
	/// (non-blocking; a full queue refuses the batch and the sink reports the gap). One background thread owns the file: it appends each
	/// batch and flushes it, so the file can be read while the game runs. The file is created exclusively and never truncated.
	/// </summary>
	public sealed class BotDecisionLogFileWriter
	{
		/// <summary>Batches the queue holds before it refuses more (about 17 s of per-tick batches at 30 ticks/s).</summary>
		public const int Capacity = 512;

		static readonly UTF8Encoding Utf8NoBom = new(false);

		readonly BlockingCollection<string> queue = new(new ConcurrentQueue<string>(), Capacity);
		readonly Stream stream;
		int faulted;

		/// <summary>True after an asynchronous write, flush, or close failure. Admission is not a durability receipt.</summary>
		public bool IsFaulted => Volatile.Read(ref faulted) != 0;

		public string FilePath { get; }

		BotDecisionLogFileWriter(string path, Stream stream)
		{
			FilePath = path;
			this.stream = stream;
			var thread = new Thread(Run) { Name = "BotDecisionLogWriter", IsBackground = true };
			thread.Start();
		}

		/// <summary>Creates the folder and the file (exclusive create) and starts the writer thread.</summary>
		public static BotDecisionLogFileWriter Create(string directory, string fileName)
		{
			Directory.CreateDirectory(directory);
			var path = Path.Combine(directory, fileName);
			var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 16);
			return new BotDecisionLogFileWriter(path, stream);
		}

		/// <summary>Enqueue one batch without blocking. False when the queue is full or already completed.</summary>
		public bool TryWrite(string batch)
		{
			try
			{
				return !IsFaulted && !queue.IsAddingCompleted && queue.TryAdd(batch);
			}
			catch (InvalidOperationException)
			{
				return false;
			}
		}

		/// <summary>No more batches: the thread writes what is queued, then closes the file. Never blocks the caller.</summary>
		public void Complete()
		{
			try
			{
				if (!queue.IsAddingCompleted)
					queue.CompleteAdding();
			}
			catch (ObjectDisposedException)
			{
			}
		}

		void Run()
		{
			try
			{
				foreach (var batch in queue.GetConsumingEnumerable())
				{
					var bytes = Utf8NoBom.GetBytes(batch);
					stream.Write(bytes, 0, bytes.Length);
					stream.Flush();
				}
			}
			catch (Exception e)
			{
				Volatile.Write(ref faulted, 1);
				Log.Write("debug", $"BOT-DECISION-LOG: writer stopped: {e.GetType().Name}: {e.Message}");
			}
			finally
			{
				try
				{
					stream.Dispose();
				}
				catch (Exception e)
				{
					Volatile.Write(ref faulted, 1);
					Log.Write("debug", $"BOT-DECISION-LOG: writer close failed: {e.GetType().Name}: {e.Message}");
				}
			}
		}
	}
}
