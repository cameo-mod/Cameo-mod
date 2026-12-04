#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT-DECISION-LOG-01 WP1: schema v1 line builder and the release null sink.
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
	}
}
