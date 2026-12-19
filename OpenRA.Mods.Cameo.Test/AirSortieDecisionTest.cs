#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class AirSortieDecisionTest
	{
		sealed class Observer : IAirSortieObserver
		{
			public bool Observing => true;
			public long Count { get; private set; }
			public long Decision() => ++Count;
			public void Strike(Actor plane, Actor target, long decision, string route, string squad, bool ready, bool automatic) { }
			public void Return(Actor plane) { }
		}

		[Test]
		public void ReadingAndReroutingPreserveTheIssuedDecision()
		{
			var host = new Observer();
			var current = new AirSortieDecision();
			Assert.That(current.For(7), Is.Zero);
			Assert.That(host.Count, Is.Zero);
			var original = current.Strike(host, 7);
			Assert.That(original, Is.EqualTo(1));
			Assert.That(current.For(7), Is.EqualTo(original));
			Assert.That(current.Strike(host, 7), Is.EqualTo(original));
			Assert.That(current.For(8), Is.Zero);
			Assert.That(host.Count, Is.EqualTo(1));
			Assert.That(current.Strike(host, 8), Is.EqualTo(2));
			current.Clear();
			Assert.That(current.For(8), Is.Zero);
			Assert.That(current.Strike(host, 8), Is.EqualTo(3));
		}
	}
}
#endif
