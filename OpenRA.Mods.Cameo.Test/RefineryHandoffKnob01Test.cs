#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// PROTOSS-STALL-FIX-01 (rank 338, ref.handoff_retries): the learned retry count's prior and clamps.
	[TestFixture]
	public class RefineryHandoffKnob01Test
	{
		[Test]
		public void PriorIsThreeAndInsideItsBounds()
		{
			var prior = new BaseBuilderBotModuleCAInfo().RefineryHandoffRetries;
			Assert.That(prior, Is.EqualTo(3));
			Assert.That(RefineryLearn.Resolve(null, BaseBuilderQueueManagerCA.RefineryHandoffKnob, prior, 0, 6), Is.EqualTo(3));
		}

		[Test]
		public void TheClampsHoldWithNoProvider()
		{
			Assert.That(RefineryLearn.Resolve(null, BaseBuilderQueueManagerCA.RefineryHandoffKnob, -2, 0, 6), Is.EqualTo(0));
			Assert.That(RefineryLearn.Resolve(null, BaseBuilderQueueManagerCA.RefineryHandoffKnob, 9, 0, 6), Is.EqualTo(6));
		}
	}
}
