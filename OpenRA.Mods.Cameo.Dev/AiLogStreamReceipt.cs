// DEV-only optional receipt, one appender/stream, single producer + single worker.
// Counts UTF-16 characters, not persisted bytes. Success means sink returned
// Appended, not durable storage or independent readback.
using System.Threading;

namespace OpenRA.Mods.Cameo.Traits
{
	internal readonly record struct AiLogStreamSnapshot(long Attempted, long Accepted, long Refused,
		long Written, long Failed, long AttemptedChars, long AcceptedChars, long RefusedChars,
		long WrittenChars, long FailedChars)
	{
		internal bool Settled => Attempted == Accepted + Refused && Accepted == Written + Failed &&
			AttemptedChars == AcceptedChars + RefusedChars && AcceptedChars == WrittenChars + FailedChars;
		internal bool Clean => Settled && Attempted > 0 && Refused == 0 && Failed == 0;
	}

	internal sealed class AiLogStreamReceipt
	{
		long attempted, accepted, refused, written, failed, attemptedChars, acceptedChars, refusedChars,
			writtenChars, failedChars, completed;
		int sealedProducer;

		// Owner thread only. No submit after seal; no locks or callbacks.
		internal bool TryBegin(int chars)
		{
			if (Volatile.Read(ref sealedProducer) != 0)
				return false;
			attempted++;
			attemptedChars += chars;
			return true;
		}

		internal void Accepted(int chars) { accepted++; acceptedChars += chars; }
		internal void Refused(int chars) { refused++; refusedChars += chars; }
		internal void Seal() => Volatile.Write(ref sealedProducer, 1);

		// Existing queue's sole worker. Publish completed only after all
		// corresponding outcome counts have been updated.
		internal void Finished(int chars, bool success)
		{
			if (success) { written++; writtenChars += chars; }
			else { failed++; failedChars += chars; }
			Interlocked.Increment(ref completed);
		}

		// Snapshot is deliberately unavailable while producer is open or any
		// accepted batch is unresolved. After seal and exact completion count,
		// both writers are finished with these counters; acquire fences suffice.
		internal bool TryGetSettled(out AiLogStreamSnapshot snapshot)
		{
			snapshot = default;
			if (Volatile.Read(ref sealedProducer) == 0 || Interlocked.Read(ref completed) != accepted)
				return false;
			snapshot = new AiLogStreamSnapshot(attempted, accepted, refused, written, failed,
				attemptedChars, acceptedChars, refusedChars, writtenChars, failedChars);
			return snapshot.Settled;
		}
	}
}
