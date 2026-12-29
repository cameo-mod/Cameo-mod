#region Copyright & License Information
/*
 * Generals content pack module (Generals Update project).
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>At most Limit sounds of a group at once, the nearest to the view first, and a clip frees its place when it ends.</summary>
	[TestFixture]
	public sealed class SoundLimitTest
	{
		static GeneralsSoundVoice Voice(long distance, int until = int.MaxValue)
		{
			return new GeneralsSoundVoice { Distance = distance, Until = until };
		}

		[Test]
		public void OnlyTheLimitSoundsAtOnce()
		{
			var limit = new GeneralsSoundLimit();
			Assert.That(limit.Offer("toxin", 2, 0, Voice(100)), Is.True);
			Assert.That(limit.Offer("toxin", 2, 0, Voice(100)), Is.True);
			Assert.That(limit.Offer("toxin", 2, 0, Voice(100)), Is.False);
			Assert.That(limit.Offer("anthrax", 2, 0, Voice(100)), Is.True, "each group has its own places");
		}

		[Test]
		public void ANearerVoiceTakesTheFarthestPlace()
		{
			var limit = new GeneralsSoundLimit();
			var near = Voice(100);
			var far = Voice(1000);
			var silenced = false;
			far.Silence = () => silenced = true;
			limit.Offer("toxin", 2, 0, near);
			limit.Offer("toxin", 2, 0, far);
			Assert.That(limit.Offer("toxin", 2, 1, Voice(900)), Is.False, "barely nearer is not enough");
			Assert.That(silenced, Is.False);
			Assert.That(limit.Offer("toxin", 2, 2, Voice(400)), Is.True);
			Assert.That(silenced, Is.True);
			Assert.That(limit.Offer("toxin", 2, 3, near), Is.True, "the near one keeps its place");
		}

		[Test]
		public void AReleasedOrEndedVoiceFreesItsPlace()
		{
			var limit = new GeneralsSoundLimit();
			var loop = Voice(0);
			limit.Offer("skid", 2, 100, loop);
			limit.Offer("skid", 2, 100, Voice(0, 165));
			Assert.That(limit.Offer("skid", 2, 101, Voice(0, 170)), Is.False);
			Assert.That(limit.Offer("skid", 2, 165, Voice(0, 230)), Is.True, "the clip has ended");
			limit.Release("skid", loop);
			Assert.That(limit.Offer("skid", 2, 166, Voice(0, 231)), Is.True);
		}
	}
}
