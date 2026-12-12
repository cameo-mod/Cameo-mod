#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// TEAM-VISIBLE-PERF-01 (design pending/TEAM_VISIBLE_PERF_01_RCA_DESIGN_01.md): the team pass asks each enemy's default visibility before the full engine call.
	// No World fixture exists for the board, so the wiring is pinned from source text; the vote rule and the AND identity are pure.
	[TestFixture]
	public sealed class TeamVisiblePerfTest
	{
		const string BoardFile = "mods/Cameo/Traits/BotModules/BotTeamObservation.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static int Count(string text, string what) => text.Split(new[] { what }, StringSplitOptions.None).Length - 1;

		static string Between(string text, string from, string to)
		{
			var start = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "missing: " + from);
			var end = text.IndexOf(to, start, StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(start), "missing: " + to);
			return text.Substring(start, end - start);
		}

		[Test]
		public void AskingTheDefaultVisibilityFirstGivesTheSameBit()
		{
			// CanBeViewedByPlayer(m) = hasDefault && modifiers(m) && default(m) (engine Actor.cs). The pass computes default(m) && CanBeViewedByPlayer(m) when the pre-test
			// exists, else CanBeViewedByPlayer(m) alone. Every term is a pure read, so evaluation order cannot change a value.
			foreach (var modifiers in new[] { false, true })
				foreach (var visible in new[] { false, true })
				{
					var full = modifiers && visible;
					var fogFirst = visible && full;
					Assert.That(fogFirst, Is.EqualTo(full), $"modifiers={modifiers} default={visible}");
				}
		}

		[Test]
		public void ThePreTestIsUsedOnlyWhileEveryMemberVotedForIt()
		{
			var none = new TeamVisibleBoard();
			Assert.That(none.FogFirst, Is.False, "no vote: the full call alone");

			var on = new TeamVisibleBoard();
			on.VoteFogFirst(true);
			on.VoteFogFirst(true);
			Assert.That(on.FogFirst, Is.True);

			var mixed = new TeamVisibleBoard();
			mixed.VoteFogFirst(true);
			mixed.VoteFogFirst(false);
			Assert.That(mixed.FogFirst, Is.False, "one member off: off for the board (the answer is the same either way)");

			var off = new TeamVisibleBoard();
			off.VoteFogFirst(false);
			Assert.That(off.FogFirst, Is.False);
		}

		[Test]
		public void TheFullCallFollowsThePreTestAndStaysTheOnlyEngineVisibilityCall()
		{
			var board = Source(BoardFile);
			Assert.That(Count(board, "CanBeViewedByPlayer("), Is.EqualTo(1), "still one call site: with the pre-test off it is the old call alone");
			Assert.That(Count(board, "in world.Actors)"), Is.EqualTo(1), "the walk is unchanged (not the dominant term: 1,000-1,300 actors in the 12-12 6v6)");

			var pass = Between(board, "var fogFirst = FogFirst;", "core.End(tick);");
			Assert.That(pass, Does.Contain("var pre = fogFirst ? DefaultVisibilityOf(a) : null;"));
			Assert.That(pass, Does.Contain("livingMember[i] = members[i].WinState == WinState.Undefined;"), "the living test is read once per pass, not once per (enemy, member)");
			var inner = Between(pass, "if (!livingMember[i])", "core.Add(a.ActorID, a, mask);");
			Assert.That(inner.IndexOf("if (pre != null && !pre.IsVisible(a, members[i]))", StringComparison.Ordinal),
				Is.LessThan(inner.IndexOf("if (a.CanBeViewedByPlayer(members[i]))", StringComparison.Ordinal)), "the default visibility is asked before the full call");
			Assert.That(inner, Does.Contain("mask |= TeamVisibleSetCore<Actor>.BitOf(i);"));

			var refresh = Between(board, "public void Refresh(World world)", "core.Begin();");
			Assert.That(refresh, Does.Contain("if (!WithinBudget(candidates.Count, living))"), "the budget rule and the all-or-nothing publish are unchanged");
		}

		[Test]
		public void TheDefaultVisibilityIsTheActorsOwnAndIsReadSafely()
		{
			var board = Source(BoardFile);
			var lookup = Between(board, "IDefaultVisibility DefaultVisibilityOf(Actor a)", "void PruneDefaultVisibility(int tick)");
			Assert.That(lookup, Does.Contain("foreach (var t in a.TraitsImplementing<IDefaultVisibility>())"), "several traits allowed: a single-trait query would throw");
			Assert.That(lookup, Does.Contain("var visibility = count == 1 ? found : null;"), "none or several: no pre-test, the full call decides");
			Assert.That(lookup, Does.Contain("if (defaultVisibility.TryGetValue(a.ActorID, out var known))"), "found once per actor id");
			Assert.That(board, Does.Not.Contain("TraitOrDefault<IDefaultVisibility>"));

			var prune = Between(board, "void PruneDefaultVisibility(int tick)", "/// <summary>Completes the pass");
			Assert.That(prune, Does.Contain("if (entry.Value.Actor.IsDead || !entry.Value.Actor.IsInWorld)"));
			Assert.That(prune, Does.Contain("if (tick - defaultVisibilityPruneTick < DefaultVisibilityPruneTicks)"));
			Assert.That(TeamVisibleBoard.DefaultVisibilityPruneTicks, Is.EqualTo(1500), "a memory bound, not a behaviour number");
		}

		[Test]
		public void TheSwitchIsOffInCodeArmedOnceInAiYamlAndHasItsRow()
		{
			var board = Source(BoardFile);
			Assert.That(board, Does.Contain("public readonly bool TeamVisibleFogFirst = false;"));
			Assert.That(board, Does.Contain("board.VoteFogFirst(Info.TeamVisibleFogFirst);"));
			Assert.That(board, Does.Contain("public bool FogFirst => fogFirstOn > 0 && !fogFirstOff;"));

			var ai = Source("packaging/ai.yaml");
			Assert.That(Regex.Matches(ai, @"\n\t\tTeamVisibleFogFirst: true\n").Count, Is.EqualTo(1));
			Assert.That(ai, Does.Contain("\tBotTeamObservation:\n\t\tRequiresCondition: genericbot\n\t\tTeamVisibleSet01: true\n\t\t# TEAM-VISIBLE-PERF-01"), "inside the one BotTeamObservation block");

			var spec = Fixture("increment_switches.yaml");
			Assert.That(spec, Does.Contain("\n  team_visible_fog_first: neutral  #"), "identical list and masks: neutral, like team_visible_set");
			Assert.That(spec, Does.Contain("\n  team_visible_fog_first: [team_visible_set]  #"), "no board, no pass");
			Assert.That(Regex.IsMatch(spec, @"\n  team_visible_fog_first: +# TEAM-VISIBLE-PERF-01\.[^\n]*\n    BotTeamObservation:\n      TeamVisibleFogFirst: true\n"), Is.True, "the switch row");
		}

		[Test]
		public void TheDevPassLineSplitsTheTerms()
		{
			var board = Source(BoardFile);
			Assert.That(board, Does.Contain(" candidates={candidateCount} walk_us={walkUs} full_calls={fullCalls} fog_skipped={fogSkipped} fog_first={(fogFirst ? 1 : 0)}"),
				"D0: the next DEV playtest shows the walk, the full calls and the pre-test refusals per pass");
			var dev = Between(board, "// TEAM-VISIBLE-PERF-01 D0:", "var living = 0;");
			Assert.That(dev, Does.Contain("var walkUs = (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMicroseconds;"));
		}
	}
}
