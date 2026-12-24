#if CAMEO_DEV_LOGGING
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class CameoTelemetryTest
	{
		[Test]
		public void PreferenceIsReadOncePerWorldAndIsolatedAcrossMatches()
		{
			var first = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			var next = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			var reads = 0;
			var preference = false;

			bool Read()
			{
				reads++;
				return preference;
			}

			Assert.That(CameoTelemetry.Enabled(null), Is.False);
			Assert.That(CameoTelemetry.Enabled(first), Is.False);
			CameoTelemetry.Capture(first, Read);
			preference = true;
			CameoTelemetry.Capture(first, Read);
			Assert.That(reads, Is.EqualTo(1));
			CameoTelemetry.Capture(next, Read);
			preference = false;
			Assert.That(CameoTelemetry.Enabled(next), Is.True);
			Assert.That(CameoTelemetry.Enabled(first), Is.False);
			Assert.That(reads, Is.EqualTo(2));
		}
	}
}
#endif
