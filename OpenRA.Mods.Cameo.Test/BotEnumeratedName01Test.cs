#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT-NAME-ONE-01 (USER 12-13): the first bot reads "Hard AI 1", identical to the observer tab. The engine message
	// (mods/common/fluent/common.ftl) selects on the plural category, and "one" (the first bot) matched no variant, so the
	// number was dropped. mods/cameo/fluent/bot_names.ftl overrides it. The override text is copied below; keep the two in step.
	[TestFixture]
	public sealed class BotEnumeratedName01Test
	{
		const string OverrideText = "enumerated-bot-name = { $name } { $number }\n";

		const string EngineText = "enumerated-bot-name =\n" +
			"    { $name } { $number ->\n" +
			"       *[zero] {\"\"}\n" +
			"        [other] { $number }\n" +
			"    }\n";

		static string Enumerated(string text, int number)
		{
			var errors = new List<object>();
			var bundle = new OpenRA.FluentBundle("en", text, e => errors.Add(e));
			Assert.That(errors, Is.Empty, "the message must parse");
			return bundle.GetMessage("enumerated-bot-name", new object[] { "name", "Hard AI", "number", number });
		}

		[Test]
		public void FirstBotIsNumberedOne()
		{
			Assert.That(Enumerated(OverrideText, 1), Is.EqualTo("Hard AI 1"));
		}

		[Test]
		public void SecondBotIsNumberedTwo()
		{
			Assert.That(Enumerated(OverrideText, 2), Is.EqualTo("Hard AI 2"));
		}

		[Test]
		public void EngineTextDropsTheFirstNumber()
		{
			// Documents the cause: the engine's plural selector prints "Hard AI " (the trailing space is the empty [zero] branch) for 1; the override above fixes it.
			Assert.That(Enumerated(EngineText, 1), Is.EqualTo("Hard AI "));
		}
	}
}
