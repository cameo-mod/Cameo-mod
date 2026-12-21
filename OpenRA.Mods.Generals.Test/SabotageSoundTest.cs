#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>Zero Hour's sabotage feedback (EA CrateCollide.cpp 195-236, AudioEventRTS.cpp 388 and 471-475: the Attack clip, then the Sound clip) as GeneralsSabotageSound decides it.</summary>
	[TestFixture]
	public sealed class SabotageSoundTest
	{
		static BitSet<TargetableType> Types(params string[] t)
		{
			return new BitSet<TargetableType>(t);
		}

		[Test]
		public void AnInfiltrationOfTheWantedTypeIsAccepted()
		{
			Assert.That(GeneralsSabotageSound.Accepts(Types("SpyInfiltrate"), Types("SpyInfiltrate")), Is.True);
		}

		[Test]
		public void AnInfiltrationWithOtherTypesIsRefused()
		{
			Assert.That(GeneralsSabotageSound.Accepts(Types("Capturable"), Types("SpyInfiltrate")), Is.False);
		}

		[Test]
		public void AnInfiltrationWithNoTypesIsRefused()
		{
			Assert.That(GeneralsSabotageSound.Accepts(default, Types("SpyInfiltrate")), Is.False);
		}

		[Test]
		public void OneWantedTypeAmongSeveralIsEnough()
		{
			Assert.That(GeneralsSabotageSound.Accepts(Types("SpyInfiltrate", "Other"), Types("SpyInfiltrate")), Is.True);
		}

		[Test]
		public void TheAttackClipComesBeforeTheSoundClip()
		{
			Assert.That(GeneralsSabotageSound.PlayOrder("isabotag.aud", "isabotab.aud"), Is.EqualTo(new[] { "isabotag.aud", "isabotab.aud" }));
		}

		[Test]
		public void NoAttackClipPlaysTheSoundClipAtOnce()
		{
			Assert.That(GeneralsSabotageSound.PlayOrder(null, "ucreddna.aud"), Is.EqualTo(new[] { "ucreddna.aud" }));
			Assert.That(GeneralsSabotageSound.PlayOrder("", "ucreddna.aud"), Is.EqualTo(new[] { "ucreddna.aud" }));
		}
	}
}
