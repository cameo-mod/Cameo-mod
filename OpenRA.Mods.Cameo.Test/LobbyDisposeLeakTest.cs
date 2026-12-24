#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

// MEM-LEAK-01 suspect 1: every Game.LobbyInfoChanged handler the lobby subscribes must be removed in Dispose.
// A handler left subscribed keeps the lobby alive through the static event, and the lobby holds its OrderManager.
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class LobbyDisposeLeakTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Lobby() => Source("mods/Cameo/Widgets/Logic/LobbyLogic.cs");

		static string DisposeBody(string text)
		{
			var start = text.IndexOf("protected override void Dispose(bool disposing)", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "the lobby overrides Dispose");
			var end = text.IndexOf("\n\t\t}\n", start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "Dispose has a closing brace");
			return text.Substring(start, end - start);
		}

		static string[] SubscribedHandlers(string text) =>
			Regex.Matches(text, @"Game\.LobbyInfoChanged \+= (\w+);").Select(m => m.Groups[1].Value).ToArray();

		[Test]
		public void EverySubscribedLobbyInfoChangedHandlerIsRemovedInDispose()
		{
			var text = Lobby();
			var dispose = DisposeBody(text);
			var handlers = SubscribedHandlers(text);
			Assert.That(handlers, Is.Not.Empty, "the lobby subscribes to LobbyInfoChanged");
			var missing = handlers.Where(h => !dispose.Contains($"Game.LobbyInfoChanged -= {h};")).ToArray();
			Assert.That(missing, Is.Empty, "handlers still subscribed after Dispose");
		}

		[Test]
		public void UpdateOptionsIsUnsubscribedInDispose()
		{
			Assert.That(DisposeBody(Lobby()), Does.Contain("Game.LobbyInfoChanged -= UpdateOptions;"));
		}

		[Test]
		public void LobbyInfoChangedSubscribeAndUnsubscribeCountsMatch()
		{
			var text = Lobby();
			var adds = Regex.Matches(text, @"Game\.LobbyInfoChanged \+=").Count;
			var removes = Regex.Matches(text, @"Game\.LobbyInfoChanged -=").Count;
			Assert.That(removes, Is.EqualTo(adds), "every LobbyInfoChanged += has a matching -=");
		}
	}
}
