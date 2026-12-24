using System;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
    [TestFixture]
    public sealed class LoadBaselineReceiptTest
    {
        static string Source(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source/mods/Cameo.Dev", name)).Replace("\r\n", "\n");

        [Test]
        public void LateWorkerCannotSettleBeforeCompletion()
        {
            var r = new AiLogStreamReceipt();
            Assert.That(r.TryBegin(7), Is.True);
            r.Accepted(7);
            r.Seal();
            Assert.That(r.TryGetSettled(out _), Is.False);
            r.Finished(7, true);
            Assert.That(r.TryGetSettled(out var snapshot), Is.True);
            Assert.That(snapshot.Clean, Is.True);
        }

        [Test]
        public void RefusedBatchCannotGiveCleanReceipt()
        {
            var r = new AiLogStreamReceipt();
            Assert.That(r.TryBegin(7), Is.True);
            r.Refused(7);
            r.Seal();
            Assert.That(r.TryGetSettled(out var snapshot), Is.True);
            Assert.That(snapshot.Clean, Is.False);
        }

        [Test]
        public void WorkerFailureCannotGiveCleanReceipt()
        {
            var r = new AiLogStreamReceipt();
            Assert.That(r.TryBegin(7), Is.True);
            r.Accepted(7);
            r.Seal();
            r.Finished(7, false);
            Assert.That(r.TryGetSettled(out var snapshot), Is.True);
            Assert.That(snapshot.Clean, Is.False);
        }

        [Test]
        public void SealedProducerRefusesNewBatch()
        {
            var r = new AiLogStreamReceipt();
            r.Seal();
            Assert.That(r.TryBegin(1), Is.False);
        }

        [Test]
        public void DisposalCancelsPollingWithoutAReceiptWrite()
        {
            var text = Source("LoadBaselineDev.cs");
            var start = text.IndexOf("void INotifyActorDisposing.Disposing", StringComparison.Ordinal);
            var end = text.IndexOf("static void WriteRow", start, StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0));
            Assert.That(end, Is.GreaterThan(start));
            var body = text.Substring(start, end - start);
            Assert.That(body, Does.Contain("awaitingReceipt = false;").And.Not.Contain("TryAppend("));
        }

        [Test]
        public void NullReceiptRemainsOptionalAndIsForwarded()
        {
            var text = Source("AiQueuedJsonlWriter.cs");
            Assert.That(text, Does.Contain("AiLogStreamReceipt receipt = null").And.Contain("new AiLogFileAppender(fileName, writer, receipt)"));
        }
    }
}