#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// M2-e S1 (M2E_STRICT_ARMING_AUDIT_DESIGN_02 section 2 step 1): the squad order door. No behaviour change, so the proof is text: the door queues once, the deduped funnel
	// goes through it, and the DEV counter is compiled out of release. The squad manager needs a World to run, so say so in the gate report: pins, not a run.
	[TestFixture]
	public sealed class SquadOrderDoorS1Test
	{
		const string Bots = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string needle) => Regex.Matches(text, Regex.Escape(needle)).Count;

		[Test]
		public void TheDoorQueuesExactlyOnceAndNamesItsSiteAtCompileTime()
		{
			var door = Source(Bots + "SquadOrderDoor.cs");
			Assert.That(Count(door, "bot.QueueOrder(order);"), Is.EqualTo(1), "the one queue call in the door");
			Assert.That(door, Does.Contain("[CallerFilePath] string file = \"\""), "the site id comes from the caller's file, at compile time");
			Assert.That(door, Does.Contain("[CallerLineNumber] int line = 0"));
			Assert.That(door, Does.Contain("Count(Path.GetFileName(file) + \":\" + line);"), "the site id is the file name and line, never a path");
		}

		[Test]
		public void TheDevCounterIsCompiledOutOfRelease()
		{
			var door = Source(Bots + "SquadOrderDoor.cs");
			Assert.That(Count(door, "#if CAMEO_DEV_LOGGING"), Is.EqualTo(2), "the call-site count and the counter");
			Assert.That(Count(door, "#endif"), Is.EqualTo(2));
		}

		[Test]
		public void TheDedupedFunnelGoesThroughTheDoorAndNoLongerQueuesDirectly()
		{
			var stateBase = Source(Bots + "Squads/States/StateBaseCA.cs");
			Assert.That(stateBase, Does.Contain("SquadOrderDoor.Issue(owner.Bot, new Order(orderName, null, target, queued, groupedActors: set));"));
			Assert.That(Count(stateBase, "owner.Bot.QueueOrder(new Order(orderName, null, target, queued, groupedActors: set));"), Is.EqualTo(0), "the funnel's direct queue is gone");
			Assert.That(Count(stateBase, "SquadOrderDoor.Issue("), Is.EqualTo(1), "one funnel line, so the 18 deduped callers are counted once at this site");
		}
	}
}
