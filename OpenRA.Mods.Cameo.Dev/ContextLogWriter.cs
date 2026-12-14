using System.Collections.Generic;
using System.Text;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Dev
{
	// Keeps each player's original bounded retry queue in the development assembly.
	// LOG-QUEUE-02: one appender per file name (it was one per row: a path hash and a SHA-256 on the sim thread for every row), and one queue request per
	// file per flush (the rows of one flush for one file are joined in chronological order, each row keeps its own newline). A player's pending list is
	// still bounded at 64 rows; a row evicted at that bound is counted (AiLogWriteQueue.EvictedRows) and reported in the final evidence line, never silent.
	internal sealed class ContextLogWriter
	{
		public const int MaxPendingRows = 64;

		sealed class PendingRow
		{
			public string Text;
			public AiLogFileAppender Appender;
			public int NextAttemptTick;
		}

		readonly Dictionary<int, List<PendingRow>> byPlayer = new();
		readonly Dictionary<string, AiLogFileAppender> appenders = new();

		public void Enqueue(int playerIndex, string fileName, string text, int tick)
		{
			if (text == null)
				return;
			if (!byPlayer.TryGetValue(playerIndex, out var rows))
				byPlayer[playerIndex] = rows = new List<PendingRow>();
			if (rows.Count >= MaxPendingRows)
			{
				rows.RemoveAt(0);
				AiLogWriteQueue.CountEvictedRow();
			}

			if (!appenders.TryGetValue(fileName, out var appender))
				appenders[fileName] = appender = new AiLogFileAppender(fileName, nameof(ContextLogWriter));

			rows.Add(new PendingRow { Text = text + "\n", Appender = appender, NextAttemptTick = tick });
		}

		public void Flush(int playerIndex, int tick, bool finalRecord = false)
		{
			if (!byPlayer.TryGetValue(playerIndex, out var rows) || rows.Count == 0)
				return;

			// The rows due now, oldest first, grouped by file (first-seen order of the files); one request per file.
			var due = new List<PendingRow>();
			foreach (var row in rows)
				if (tick >= row.NextAttemptTick)
					due.Add(row);

			if (due.Count == 0)
				return;

			var files = new List<AiLogFileAppender>();
			foreach (var row in due)
				if (!files.Contains(row.Appender))
					files.Add(row.Appender);

			foreach (var file in files)
			{
				var text = new StringBuilder();
				var group = new List<PendingRow>();
				foreach (var row in due)
				{
					if (row.Appender != file)
						continue;

					text.Append(row.Text);
					group.Add(row);
				}

				var result = file.TryAppend(text.ToString(), tick, out var next, finalRecord);
				if (result == AiLogAppendResult.RetryableFailure && !file.IsTerminal)
				{
					foreach (var row in group)
						row.NextAttemptTick = next;
				}
				else
				{
					foreach (var row in group)
						rows.Remove(row);
				}
			}
		}
	}
}
