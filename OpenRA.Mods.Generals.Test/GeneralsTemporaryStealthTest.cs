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
	/// <summary>The Stealth General's temporary stealth on collectors.</summary>
	[TestFixture]
	public sealed class GeneralsTemporaryStealthTest
	{
		[Test]
		public void LastsItsTicksAndEnds()
		{
			var t = new TemporaryStealthTimer();
			Assert.That(t.Active, Is.False);
			t.Start(3);
			t.Tick();
			t.Tick();
			Assert.That(t.Active, Is.True);
			t.Tick();
			Assert.That(t.Active, Is.False);
			t.Tick();
			Assert.That(t.Left, Is.Zero);
		}

		[Test]
		public void ADropOffStartsItAgainAndAnOrderEndsIt()
		{
			var t = new TemporaryStealthTimer();
			t.Start(600);
			t.Tick();
			t.Start(600);
			Assert.That(t.Left, Is.EqualTo(600));
			t.Cancel();
			Assert.That(t.Active, Is.False);
		}

		[Test]
		public void OnlyACashDropAtAHiddenBuildingEarnsIt()
		{
			Assert.That(TemporaryStealthTimer.Earned(true, 5, 0), Is.True);
			Assert.That(TemporaryStealthTimer.Earned(true, 5, 3), Is.True);
			Assert.That(TemporaryStealthTimer.Earned(false, 5, 0), Is.False);
			Assert.That(TemporaryStealthTimer.Earned(true, 5, 5), Is.False);
			Assert.That(TemporaryStealthTimer.Earned(true, 0, 0), Is.False);
		}

		[Test]
		public void TheDefaultIsTwentyRetailSeconds()
		{
			Assert.That(new GeneralsTemporaryStealthInfo().Duration, Is.EqualTo(20 * 30));
		}
	}
}
