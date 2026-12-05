#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT-DECISION-LOG-01 WP1: schema v1 line builder, the release null sink, and the hub's source registration.
	[TestFixture]
	public sealed class BotDecisionLineTest
	{
		[Test]
		public void BuildsOneObjectWithFixedLeadingKeys()
		{
			var line = BotDecisionLine.Begin("decision", 1234, "mcv_expansion")
				.Int("seat", 2)
				.Bool("chosen", true)
				.Long("seed", 987654321012L)
				.Build();

			Assert.That(line, Is.EqualTo(
				"{\"v\":1,\"kind\":\"decision\",\"t\":1234,\"module\":\"mcv_expansion\",\"seat\":2,\"chosen\":true,\"seed\":987654321012}"));
		}

		[Test]
		public void EscapesQuotesBackslashesAndControlCharacters()
		{
			var line = BotDecisionLine.Begin("state", 0)
				.Str("name", "a\"b\\c\nd\te\u0001")
				.Build();

			Assert.That(line, Does.Contain("\"name\":\"a\\\"b\\\\c\\nd\\te\\u0001\""));
		}

		[Test]
		public void NullStringWritesJsonNull()
		{
			var line = BotDecisionLine.Begin("seat", 0).Str("faction", null).Build();

			Assert.That(line, Does.Contain("\"faction\":null"));
		}

		[Test]
		public void NullSinkIsDisabledAndAcceptsEverythingSilently()
		{
			var sink = NullBotDecisionSink.Instance;

			Assert.That(sink.Enabled, Is.False);
			Assert.DoesNotThrow(() => sink.Commit(BotDecisionLine.Begin("state", 300)));
			Assert.DoesNotThrow(() => sink.Register(null));
		}

		[Test]
		public void HubDefaultsToTheNullSink()
		{
			var hub = new CameoLogHub();

			Assert.That(hub.Decisions, Is.SameAs(NullBotDecisionSink.Instance));
			Assert.That(hub.Decisions.Enabled, Is.False);
		}

#if CAMEO_DEV_LOGGING // the replay queue exists only in DEV builds (release retains nothing)
		[Test]
		public void HubReplaysSourcesRegisteredBeforeTheSinkIsInstalled()
		{
			var hub = new CameoLogHub();
			var first = new FakeSource("mcv_expansion");
			var second = new FakeSource("refinery");
			hub.RegisterDecisionSource(first);
			hub.RegisterDecisionSource(second);

			var sink = new RecordingBotDecisionSink();
			hub.InstallDecisions(sink);

			Assert.That(sink.Registered, Is.EqualTo(new[] { first, second }));
		}

#endif

#if CAMEO_DEV_LOGGING // a source registered before install is replayed: DEV only
		[Test]
		public void HubForwardsSourcesRegisteredAfterTheSinkIsInstalled()
		{
			var hub = new CameoLogHub();
			var early = new FakeSource("early");
			hub.RegisterDecisionSource(early);

			var sink = new RecordingBotDecisionSink();
			hub.InstallDecisions(sink);

			var late = new FakeSource("late");
			hub.RegisterDecisionSource(late);

			Assert.That(sink.Registered, Is.EqualTo(new[] { early, late }));
		}

#endif

#if CAMEO_DEV_LOGGING // queued registration: DEV only
		[Test]
		public void HubRegistersEachSourceOnceWhenInstalledAfterRegistration()
		{
			var hub = new CameoLogHub();
			var only = new FakeSource("only");
			hub.RegisterDecisionSource(only);

			var sink = new RecordingBotDecisionSink();
			hub.InstallDecisions(sink);

			Assert.That(sink.Registered, Has.Count.EqualTo(1));
		}

#endif

		[Test]
		public void HubRejectsASecondSink()
		{
			var hub = new CameoLogHub();
			hub.InstallDecisions(new RecordingBotDecisionSink());

			Assert.Throws<InvalidOperationException>(() => hub.InstallDecisions(new RecordingBotDecisionSink()));
		}

		[Test]
		public void HubReleaseDropsQueuedSourcesAndKeepsNoneAfterward()
		{
			var hub = new CameoLogHub();
			hub.RegisterDecisionSource(new FakeSource("before"));
			hub.ReleaseDecisionSources();
			hub.RegisterDecisionSource(new FakeSource("after"));

			var sink = new RecordingBotDecisionSink();
			hub.InstallDecisions(sink);

			Assert.That(sink.Registered, Is.Empty);
		}

#if CAMEO_DEV_LOGGING // the first-tick release exists only in DEV builds (ITick is compiled out of release)
		[Test]
		public void HubFirstTickReleasesQueuedSourcesWhenNoSinkIsInstalled()
		{
			// Release path: no installer runs, so the hub's own first tick drops the queue.
			var hub = new CameoLogHub();
			hub.RegisterDecisionSource(new FakeSource("queued"));
			((ITick)hub).Tick(null);

			var sink = new RecordingBotDecisionSink();
			hub.RegisterDecisionSource(new FakeSource("late"));
			hub.InstallDecisions(sink);

			Assert.That(sink.Registered, Is.Empty);
		}

#endif

		// Test double: a source that only has a module id. The line methods are never called here.
		sealed class FakeSource : IBotDecisionSource
		{
			public FakeSource(string moduleId) { ModuleId = moduleId; }

			public string ModuleId { get; }
			public void DescribeSwitches(IBotDecisionSink sink, int tick) { }
			public void DescribeState(IBotDecisionSink sink, int tick) { }
		}

		// Test double: an enabled sink that records registrations and counts commits.
		sealed class RecordingBotDecisionSink : IBotDecisionSink
		{
			public readonly List<IBotDecisionSource> Registered = new();
			public int Committed { get; private set; }

			public bool Enabled => true;
			public void Register(IBotDecisionSource source) => Registered.Add(source);
			public void Commit(BotDecisionLine line) => Committed++;
		}
	}
}
