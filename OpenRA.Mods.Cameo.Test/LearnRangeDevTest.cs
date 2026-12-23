using System.IO;
using System.Text;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class LearnRangeDevTest
	{
		[Test]
		public void SharedTailRequiresAnExactCompleteBatchAndExclusiveHasNoPrefix()
		{
			var path = Path.GetTempFileName();
			try
			{
				const string Prior = "old\n";
				const string Rows = "one\ntwø\n";
				File.WriteAllText(path, Prior + Rows, new UTF8Encoding(false));
				var range = LearnRangeDev.Verify(path, Rows, false);
				Assert.That(range.Offset, Is.EqualTo(4));
				Assert.That(range.Bytes, Is.EqualTo(Encoding.UTF8.GetByteCount(Rows)));
				Assert.That(range.Rows, Is.EqualTo(2));
				Assert.Throws<InvalidDataException>(() => LearnRangeDev.Verify(path, Rows, true));
				Assert.Throws<InvalidDataException>(() => LearnRangeDev.Verify(path, "ne\ntwø\n", false));
				Assert.Throws<InvalidDataException>(() => LearnRangeDev.Verify(path, "bad\ntwø\n", false));
				File.AppendAllText(path, "x");
				Assert.Throws<InvalidDataException>(() => LearnRangeDev.Verify(path, Rows, false));
			}
			finally
			{
				File.Delete(path);
			}
		}
	}
}
