#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// BDL-HARDEN-01: the decision log stays pure and bounded. A missing resource provider writes no resource fields (absent, not 0),
	/// a disabled module clears its window counters, every dump row carries its own time ("dump_us"), and the game-over dump touches
	/// at most FinishStateSourceCap sources.
	/// </summary>
	[TestFixture]
	public sealed class BdlHarden01Test
	{
		static string LogSource() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/ModularBot.DecisionLog.cs")).Replace("\r\n", "\n");

		sealed class OneRowSource : IBotDecisionSource
		{
			public string ModuleId => "fake";
			public void DescribeSwitches(IBotDecisionSink sink, int tick) { }
			public void DescribeState(IBotDecisionSink sink, int tick) => sink.Commit(BotDecisionLine.Begin("state", tick, "fake").Int("x", 1));
		}

		[Test]
		public void AMissingResourceProviderWritesNoResourceFields()
		{
			var text = LogSource();
			Assert.That(text, Does.Contain("if (moduleLogResources != null)"));
			Assert.That(text, Does.Not.Contain("moduleLogResources?.Cash ?? 0"));
			Assert.That(text, Does.Not.Contain("moduleLogResources?.Earned ?? 0"));
		}

		[Test]
		public void ADisabledModuleClearsItsWindowCounters()
		{
			var text = LogSource();
			Assert.That(text, Does.Contain("The window ends here too"));
			Assert.That(text, Does.Contain("ordersByIssuer.Remove(label, out _);"));
		}

		[Test]
		public void EveryDumpRowCarriesItsOwnTime()
		{
			var batches = new List<string>();
			var sink = new BotDecisionLogSink(b => { batches.Add(b); return true; }, () => { });
			sink.Tick(1, t => sink.Commit(BotDecisionLine.Begin("header", t)));
			sink.Register(new OneRowSource());
			sink.Tick(300, _ => { });
			var lines = string.Concat(batches).Split('\n', StringSplitOptions.RemoveEmptyEntries);
			var state = lines.Single(l => l.Contains("\"kind\":\"state\""));
			Assert.That(state, Does.Contain("\"dump_us\":"));
		}

		[Test]
		public void TheGameOverDumpIsBounded()
		{
			var batches = new List<string>();
			var sink = new BotDecisionLogSink(b => { batches.Add(b); return true; }, () => { });
			sink.Tick(1, t => sink.Commit(BotDecisionLine.Begin("header", t)));
			for (var i = 0; i < 6; i++)
				sink.Register(new OneRowSource());
			sink.Finish(5, "game_over");
			var lines = string.Concat(batches).Split('\n', StringSplitOptions.RemoveEmptyEntries);
			Assert.That(lines.Count(l => l.Contains("\"kind\":\"state\"")), Is.EqualTo(BotDecisionLogSink.FinishStateSourceCap));
			var end = lines.Single(l => l.Contains("\"kind\":\"end\""));
			Assert.That(end, Does.Contain($"\"finish_states_dumped\":{BotDecisionLogSink.FinishStateSourceCap}"));
			Assert.That(end, Does.Contain($"\"finish_states_skipped\":{6 - BotDecisionLogSink.FinishStateSourceCap}"));
		}
	}
}
