#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>A pilot bailing out is heard only by a viewer who can see the spot, as retail's shrouded event is.</summary>
	[TestFixture]
	public sealed class EjectPilotAudibleTest
	{
		[TestCase(false, false, false, true)]
		[TestCase(false, true, false, false)]
		[TestCase(false, false, true, false)]
		[TestCase(true, true, true, true)]
		public void TheSoundNeedsSightUnlessSetOtherwise(bool audibleThroughFog, bool shrouded, bool fogged, bool heard)
		{
			Assert.That(GeneralsConditionSound.Heard(audibleThroughFog, shrouded, fogged), Is.EqualTo(heard));
		}

		[Test]
		public void OtherConditionSoundsStayAudibleThroughFog()
		{
			Assert.That(new GeneralsConditionSoundInfo().AudibleThroughFog, Is.True);
		}
	}
}
