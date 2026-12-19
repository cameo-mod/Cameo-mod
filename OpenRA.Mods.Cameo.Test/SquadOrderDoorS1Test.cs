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
	// M2-e S1 (M2E_STRICT_ARMING_AUDIT_DESIGN_02 section 2 step 1): the squad order door. No behaviour change, so the proof is text: the DEV overload takes the caller's
	// file and line, the release overload takes no caller information, and the deduped funnel goes through the door. The squad manager needs a World to run, so say so
	// in the gate report: pins, not a run.
	[TestFixture]
	public sealed class SquadOrderDoorS1Test
	{
		const string Bots = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static int Count(string text, string needle) => Regex.Matches(text, Regex.Escape(needle)).Count;

		static string Body(string text, string from, string to)
		{
			var a = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), from);
			var b = text.IndexOf(to, a + from.Length, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), to);
			return text[a..b];
		}

		[Test]
		public void TheDoorHasOneQueueCallPerBuildAndTheDevOneNamesItsSite()
		{
			var door = Source(Bots + "SquadOrderDoor.cs");
			Assert.That(Count(door, "bot.QueueOrder(order);"), Is.EqualTo(2), "one queue call in the DEV overload, one in the release overload");
			Assert.That(door, Does.Contain("[CallerFilePath] string file = \"\""), "the DEV site id comes from the caller's file, at compile time");
			Assert.That(door, Does.Contain("[CallerLineNumber] int line = 0"));
			Assert.That(door, Does.Contain("var key = (bot.Player, file, line);"), "the DEV key is the (seat, file, line) tuple, no string per order");
			Assert.That(door, Does.Contain("if (!DevIssuedCounts.TryGetValue(key, out var tally))"));
		}

		[Test]
		public void TheReleaseOverloadTakesNoCallerInformation()
		{
			var door = Source(Bots + "SquadOrderDoor.cs");
			Assert.That(Count(door, "#if CAMEO_DEV_LOGGING"), Is.EqualTo(1));
			Assert.That(Count(door, "#else"), Is.EqualTo(1));
			Assert.That(Count(door, "#endif"), Is.EqualTo(1));
			var release = Body(door, "#else", "#endif");
			Assert.That(release, Does.Not.Contain("Caller"), "no builder path or line is baked into the release assembly");
			Assert.That(release, Does.Contain("public static void Issue(IBot bot, Order order) => bot.QueueOrder(order);"));
		}

		[Test]
		public void TheDedupedFunnelGoesThroughTheDoorAndNoLongerQueuesDirectly()
		{
			var stateBase = Source(Bots + "Squads/States/StateBaseCA.cs");
			Assert.That(stateBase, Does.Contain("SquadOrderDoor.Issue(owner.Bot, new Order(orderName, null, target, queued, groupedActors: set));"));
			Assert.That(Count(stateBase, "owner.Bot.QueueOrder(new Order(orderName, null, target, queued, groupedActors: set));"), Is.EqualTo(0), "the funnel's direct queue is gone");
			Assert.That(Count(stateBase, "SquadOrderDoor.Issue("), Is.EqualTo(5), "the funnel line (the 18 deduped callers are counted once at this site) plus the four later M2-e S2 door sites in StateBaseCA (12-19 integration recount; S1 alone had 1)");
		}
	}
}
