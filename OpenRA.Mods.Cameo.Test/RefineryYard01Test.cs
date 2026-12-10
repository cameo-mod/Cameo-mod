#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// REFINERY-YARD-01 (F-B1, PLAYTEST_20261210_6V6_BEHAV_RCA_01 B1): the refinery site search keys its handoff checks on the yard the refinery is
	// for (ServedYardOf), not on the building whose queue holds it. A shared queue serves a bound yard that is not the producer.
	[TestFixture]
	public sealed class RefineryYard01Test
	{
		static string Source(string rel) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source/mods/", rel));

		[Test]
		public void TheSearchChecksTheServedYardNotTheProducer()
		{
			var search = Source("CA/Traits/BotModules/BotModuleLogic/RefinerySiteSearch.cs");
			Assert.That(search, Does.Contain("static uint ServedYardOf(IBotExpansionTargetProvider law, uint producerId) => law.RefineryHandoffYard(producerId, out _);"));
			Assert.That(search, Does.Contain("|| law.RefineryHandoffField(ServedYardOf(law, queue.Actor.ActorID)).HasValue"), "the episode bind skips an item whose served yard has a handoff field");
			Assert.That(search, Does.Contain("if (law.RefineryHandoffField(ServedYardOf(law, e.Producer.ActorID)).HasValue && e.Outstanding == null)"), "the Visit yield checks the served yard");
			Assert.That(search, Does.Contain("if (e.Outstanding == null && law.RefineryHandoffField(ServedYardOf(law, e.Producer.ActorID)).HasValue)"), "the later yield checks the served yard");
			Assert.That(search, Does.Not.Contain("RefineryHandoffField(queue.Actor.ActorID)"), "no producer-keyed handoff check remains in the bind");
			Assert.That(search, Does.Not.Contain("RefineryHandoffField(e.Producer.ActorID)"), "no producer-keyed handoff check remains in the visit");
		}
	}
}
