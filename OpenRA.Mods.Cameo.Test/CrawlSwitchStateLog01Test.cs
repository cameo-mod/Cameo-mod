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
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// NW-REGRESS-01 (Orchestrator order for the leave-one-out, Leader ruling R2 12-01): one DEV-only line with the EFFECTIVE crawl switch states of a bot (the rows are coupled, so the yaml alone
	// does not say which were live). Release builds contain none of it.
	[TestFixture]
	public sealed class CrawlSwitchStateLog01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		const string Planner = "mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs";

		[Test]
		public void TheLineNamesEveryRowAndEachFlagFlipsOnlyItsOwnToken()
		{
			const string allOff = "law off, crawl_advance_only off, crawl_ally_anchor off, crawl_target_sticky off, crawl_sticky_expiry off, crawl_pause_bound off, cap 0 cells";
			Assert.That(ExpansionPlannerBotModule.CrawlSwitchStateText(false, false, false, false, false, false, 0), Is.EqualTo(allOff));
			Assert.That(ExpansionPlannerBotModule.CrawlSwitchStateText(true, true, true, true, true, true, 30),
				Is.EqualTo("law on, crawl_advance_only on, crawl_ally_anchor on, crawl_target_sticky on, crawl_sticky_expiry on, crawl_pause_bound on, cap 30 cells"));

			var one = new[]
			{
				ExpansionPlannerBotModule.CrawlSwitchStateText(true, false, false, false, false, false, 0).Replace("law on", "law off"),
				ExpansionPlannerBotModule.CrawlSwitchStateText(false, true, false, false, false, false, 0).Replace("crawl_advance_only on", "crawl_advance_only off"),
				ExpansionPlannerBotModule.CrawlSwitchStateText(false, false, true, false, false, false, 0).Replace("crawl_ally_anchor on", "crawl_ally_anchor off"),
				ExpansionPlannerBotModule.CrawlSwitchStateText(false, false, false, true, false, false, 0).Replace("crawl_target_sticky on", "crawl_target_sticky off"),
				ExpansionPlannerBotModule.CrawlSwitchStateText(false, false, false, false, true, false, 0).Replace("crawl_sticky_expiry on", "crawl_sticky_expiry off"),
				ExpansionPlannerBotModule.CrawlSwitchStateText(false, false, false, false, false, true, 0).Replace("crawl_pause_bound on", "crawl_pause_bound off"),
			};
			foreach (var line in one)
				Assert.That(line, Is.EqualTo(allOff), "each flag changes exactly its own token");

			Assert.That(ExpansionPlannerBotModule.CrawlSwitchStateText(false, false, false, false, false, false, 1234567), Does.EndWith("cap 1234567 cells"), "the cap is culture-invariant, no group separator");
		}

		[Test]
		public void TheLineReadsTheEffectiveStatesNotTheConfigFlagsAndIsPolledAndLoggedOnChangeOnly()
		{
			var p = Source(Planner);
			Assert.That(p, Does.Contain("CrawlSwitchStateText(LawActive, CrawlAdvanceOnlyOn, CrawlAllyAnchorOn, CrawlTargetStickyOn, CrawlStickyExpiryOn, CrawlPauseBoundOn, CrawlMaxDistanceCells());"),
				"the effective properties (config AND ablation AND law), the same ones the placement reads");

			var start = p.IndexOf("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid CrawlSwitchStateLog()", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0), "the logger is [Conditional]: its call vanishes from a release build");
			var body = p.Substring(start, p.IndexOf("/// <summary>\n\t\t/// REF-1: a pending anchor commit", start, StringComparison.Ordinal) - start);
			Assert.That(body, Does.Contain("if (now < nextCrawlSwitchPollTick)\n\t\t\t\treturn;"));
			Assert.That(body, Does.Contain("nextCrawlSwitchPollTick = now + 25;"), "polled every 25 ticks");
			Assert.That(body, Does.Contain("if (state == lastCrawlSwitchState)\n\t\t\t\treturn;"), "logged on the first poll and whenever a state changes");
			Assert.That(body, Does.Contain("Log.Write(\"debug\", $\"AI ({player.ClientIndex}): seat={player.InternalName} CRAWL-SWITCHES {state}, tick {now}\");"));

			// a release view: the DEV regions removed leave an empty method, no field, no log line
			var release = Regex.Replace(body, "#if CAMEO_DEV_LOGGING.*?#endif", string.Empty, RegexOptions.Singleline);
			Assert.That(release, Does.Not.Contain("Log.Write"));
			Assert.That(release, Does.Not.Contain("lastCrawlSwitchState"));
			Assert.That(release, Does.Not.Contain("CrawlAdvanceOnlyOn"), "a release build evaluates no switch property here");

			var fields = p.IndexOf("#if CAMEO_DEV_LOGGING\n\t\tstring lastCrawlSwitchState;\n\t\tint nextCrawlSwitchPollTick;\n#endif", StringComparison.Ordinal);
			Assert.That(fields, Is.GreaterThan(0), "the two fields exist only in a DEV build");
		}

		[Test]
		public void TheCallSitsAfterTheResourceMapResolutionBeforeAnyPlannerWorkAndOutsideEveryCondition()
		{
			var p = Source(Planner);
			var visit = p.IndexOf("void BotTickVisit(IBot bot)\n\t\t{\n\t\t\t// EXPAND-FIX-01: one bounded page", StringComparison.Ordinal);
			Assert.That(visit, Is.GreaterThan(0), "the body still starts as the slow-call guard test pins it");
			var call = p.IndexOf("\t\t\tCrawlSwitchStateLog(); // DEV only: the effective crawl switch states", visit, StringComparison.Ordinal);
			var idle = p.IndexOf("Idle(resourceMap == null ?", visit, StringComparison.Ordinal);
			var mcvSafe = p.IndexOf("McvSafeTick(bot);", visit, StringComparison.Ordinal);
			Assert.That(call, Is.GreaterThan(idle), "after the no-resource-map early return");
			Assert.That(call, Is.LessThan(mcvSafe), "before the planner's own work");
			Assert.That(p, Does.Not.Match(@"if \([^\n]*CrawlSwitchStateLog"), "never inside a condition");
			Assert.That(Regex.Matches(p, @"\bCrawlSwitchStateLog\(\)").Count, Is.EqualTo(2), "one definition, one call");
		}
	}
}
