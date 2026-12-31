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
	/// <summary>A pool's closing sound is played once, when a loop that was sounding reaches the end of the pool.</summary>
	[TestFixture]
	public sealed class PoolEndSoundTest
	{
		[Test]
		public void ALoopThatRunsOutIsClosed()
		{
			Assert.That(GeneralsPoolSound.EndDue(true, 0, 180), Is.True);
		}

		[Test]
		public void ASilentPoolIsNot()
		{
			Assert.That(GeneralsPoolSound.EndDue(false, 0, 180), Is.False);
		}

		[Test]
		public void ARemovalBeforeTheEndIsNot()
		{
			Assert.That(GeneralsPoolSound.EndDue(true, 40, 180), Is.False);
		}

		[Test]
		public void ASoundThatFollowsItsActorClosesWithIt()
		{
			Assert.That(GeneralsPoolSound.EndDue(true, 0, 0), Is.True);
		}
	}
}
