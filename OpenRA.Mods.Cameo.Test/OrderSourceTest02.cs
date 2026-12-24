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
using System.Linq;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// PRESSURE-C4 P4 (Fable C3/C4): the order-source tag is DEV-only log data. Source pins: the scope methods are [Conditional], the row writer is inside #if CAMEO_DEV_LOGGING,
	/// the tag is separate from BotIssuer, and no decision file reads it.
	/// </summary>
	[TestFixture]
	public class OrderSourceTest02
	{
		static string Root()
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return dir.FullName;
		}

		static string RepoFile(string relative) => File.ReadAllText(Path.Combine(Root(), relative)).Replace("\r\n", "\n");

		const string Tag = "OpenRA.Mods.CA/Traits/BotModules/BotOrderSource.cs";

		[Test]
		public void EveryScopeMethodIsConditionalOnTheDevSymbol()
		{
			var src = RepoFile(Tag);
			foreach (var method in new[] { "public static void Enter(", "public static void Exit(", "public static void Reset(" })
			{
				var at = src.IndexOf(method, StringComparison.Ordinal);
				Assert.That(at, Is.GreaterThan(0), method);
				Assert.That(src.Substring(Math.Max(0, at - 60), Math.Min(60, at)), Does.Contain("[Conditional(\"CAMEO_DEV_LOGGING\")]"), method);
			}
		}

		[Test]
		public void TheRowWriterIsCompiledOnlyInDevBuilds()
		{
			var src = RepoFile("OpenRA.Mods.Cameo/Traits/ModularBot.OrderSource.cs");
			Assert.That(src, Does.Contain("#if CAMEO_DEV_LOGGING"));
			Assert.That(src.TrimEnd(), Does.EndWith("#endif"));
			Assert.That(src, Does.Contain("\"order_src\""));
			var bot = RepoFile("OpenRA.Mods.Cameo/Traits/ModularBot.cs");
			var call = bot.IndexOf("NoteOrderSource(", StringComparison.Ordinal);
			Assert.That(call, Is.GreaterThan(0));
			Assert.That(bot.LastIndexOf("#if CAMEO_DEV_LOGGING", call, StringComparison.Ordinal), Is.GreaterThan(bot.LastIndexOf("#endif", call, StringComparison.Ordinal)), "the call is inside a DEV #if block");
		}

		[Test]
		public void TheTagIsSeparateFromTheIssuer()
		{
			Assert.That(RepoFile("OpenRA.Mods.CA/Traits/BotModules/BotIssuer.cs"), Does.Not.Contain("BotOrderSource"));
			Assert.That(RepoFile(Tag), Does.Not.Contain("BotIssuer.IssueAs"));
		}

		[Test]
		public void OnlyTheLogPathReadsTheTag()
		{
			var shadow = RepoFile("OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.cs");
			Assert.That(shadow, Does.Contain("var context = BotOrderSource.TryKey(out var source, out var detail, out var code, out var tier)\n\t\t\t\t\t? BotOrderSource.Describe(source, detail, code, null) : \"unavailable\";"));
			var allowed = new[] { "BotOrderSource.cs", "ModularBot.OrderSource.cs" };
			foreach (var file in Directory.EnumerateDirectories(Root(), "OpenRA.Mods.*").SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories))
				.Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)
					&& !f.Contains("_gate_out") && !f.EndsWith("OrderSourceTest.cs", StringComparison.Ordinal)
					&& !f.EndsWith("OrderSourceTest02.cs", StringComparison.Ordinal)))
			{
				if (allowed.Contains(Path.GetFileName(file)))
					continue;

				var text = File.ReadAllText(file);
				var i = 0;
				while ((i = text.IndexOf("BotOrderSource.", i, StringComparison.Ordinal)) >= 0)
				{
					var call = text.Substring(i, Math.Min(40, text.Length - i));
					if (file.EndsWith(Path.Combine("OpenRA.Mods.Cameo.Test", "AttackOpeningsShadowTest.cs"), StringComparison.Ordinal) &&
						call.StartsWith("BotOrderSource.TryKey(", StringComparison.Ordinal) && i > 0 && text[i - 1] == '"')
					{
						// This is the source-pin string in the test, not a call to the API.
					}
					else if (file.EndsWith(Path.Combine("OpenRA.Mods.CA", "Traits", "BotModules", "SquadManagerBotModuleCA.cs"), StringComparison.Ordinal) &&
						(call.StartsWith("BotOrderSource.TryKey(", StringComparison.Ordinal) || call.StartsWith("BotOrderSource.Describe(", StringComparison.Ordinal)))
					{
						var open = text.LastIndexOf("#if CAMEO_DEV_LOGGING", i, StringComparison.Ordinal);
						var close = text.LastIndexOf("#endif", i, StringComparison.Ordinal);
						var otherwise = text.LastIndexOf("#else", i, StringComparison.Ordinal);
						Assert.That(open, Is.GreaterThan(close).And.GreaterThan(otherwise), file + ": DEV shadow only: " + call);
					}
					else
						Assert.That(call, Does.Match(@"BotOrderSource\.(Enter|Exit|Reset|Depth)"), file + ": " + call);
					i++;
				}
			}
		}

		[Test]
		public void EveryEnterHasAnExitInItsFile()
		{
			foreach (var file in new[]
			{
				"OpenRA.Mods.CA/Traits/BotModules/Squads/SquadCA.cs",
				"OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.PressureDirector.cs",
			})
			{
				var text = RepoFile(file);
				var enters = text.Split(new[] { "BotOrderSource.Enter(" }, StringSplitOptions.None).Length - 1;
				var exits = text.Split(new[] { "BotOrderSource.Exit(" }, StringSplitOptions.None).Length - 1;
				Assert.That(enters, Is.GreaterThan(0), file);
				Assert.That(exits, Is.EqualTo(enters), file);
			}
		}

		[Test]
		public void TheBotResetsAndPinsTheDepthEveryModuleCall()
		{
			var bot = RepoFile("OpenRA.Mods.Cameo/Traits/ModularBot.cs");
			Assert.That(bot, Does.Contain("BotOrderSource.Reset();"));
			Assert.That(bot, Does.Contain("BotOrderSource.Depth != 0"));
		}

		[Test]
		public void TheRowCarriesTheFixedSchema()
		{
			var src = RepoFile("OpenRA.Mods.Cameo/Traits/ModularBot.OrderSource.cs");
			foreach (var key in new[] { "\"seat\"", "\"topic\"", "\"reason\"", "\"issuer\"", "\"order\"", "\"members\"", "\"x\"", "\"y\"", "\"cell\"", "\"tier\"", "\"dropped\"" })
				Assert.That(src, Does.Contain(key), key);
		}

		[Test]
		public void TheRowWriterIsCappedPerTickAndPrunesOldKeys()
		{
			var src = RepoFile("OpenRA.Mods.Cameo/Traits/ModularBot.OrderSource.cs");
			Assert.That(src, Does.Contain("const int OrderSrcRowsPerTick = 8;"));
			Assert.That(src, Does.Contain("orderSrcRowsThisTick >= OrderSrcRowsPerTick"));
			Assert.That(src, Does.Contain("orderSrcLast.Remove(key)"), "old dedupe keys are pruned");
			Assert.That(src.IndexOf("PruneOrderSource(now);", StringComparison.Ordinal), Is.LessThan(src.IndexOf("orderSrcLast.TryGetValue(key", StringComparison.Ordinal)));
		}
	}
}
