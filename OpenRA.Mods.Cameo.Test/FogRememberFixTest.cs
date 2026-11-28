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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// FOG-REMEMBER-FIX-01 (FullStack finding, Sol FIX, plan FOGREM_DEFENCEVALUE_FIX_PLAN_01 rev 2): the engineer's enemy scans read observed data only. A scan never selects by the
	/// live position or Info of an actor the bot cannot see and never centres on an unseen target's live position; what is not in view is a frozen record or nothing; no usable
	/// evidence is never a zero defence. Row fog_remember off = each site's old statement in its Live twin. There is no live-world harness, so the contract is the pure record
	/// rule plus source pins (as with the Sol FIX pins of FOG-REMEMBER-01).
	/// </summary>
	[TestFixture]
	public sealed class FogRememberFixTest
	{
		const string EngineerPath = "OpenRA.Mods.Cameo/Traits/BotModules/EngineerBotModule.cs";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		// The text of one member: from its signature line to the first closing brace at the member's indent (two tabs) or the end of an expression-bodied member.
		static string Member(string source, string signature)
		{
			var start = source.IndexOf(signature, StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThanOrEqualTo(0), "member not found: " + signature);
			Assert.That(source.IndexOf(signature, start + 1, StringComparison.Ordinal), Is.EqualTo(-1), "member declared twice: " + signature);
			var end = source.IndexOf("\n\t\t}\n", start, StringComparison.Ordinal);
			var semi = source.IndexOf(";\n", start, StringComparison.Ordinal);
			if (source.IndexOf("{", start, StringComparison.Ordinal) is var brace && (brace < 0 || (semi >= 0 && semi < brace)))
				end = semi;

			Assert.That(end, Is.GreaterThan(start));
			return source.Substring(start, end - start);
		}

		[Test]
		public void ARecordIsAnObservationOnlyWhenValidShownNowNotHiddenAndNotShrouded()
		{
			for (var mask = 0; mask < 16; mask++)
			{
				var isValid = (mask & 1) != 0;
				var visible = (mask & 2) != 0;
				var hidden = (mask & 4) != 0;
				var shrouded = (mask & 8) != 0;
				Assert.That(FogEngCrateGate.RecordUsable(isValid, visible, hidden, shrouded), Is.EqualTo(isValid && visible && !hidden && !shrouded), "mask " + mask);
			}

			Assert.That(FogEngCrateGate.RecordUsable(true, true, false, false), Is.True, "the one usable combination");
		}

		[Test]
		public void TheScanOriginBranchesBeforeReadingAnyPosition()
		{
			var origin = Member(RepoFile(EngineerPath), "WPos? ObservedOrigin(Actor target)");
			var viewed = origin.IndexOf("if (target.CanBeViewedByPlayer(player))\n\t\t\t\treturn target.CenterPosition;", StringComparison.Ordinal);
			Assert.That(viewed, Is.GreaterThan(0), "a target in view is scanned at its live position");
			Assert.That(origin.Split("target.CenterPosition").Length - 1, Is.EqualTo(1), "the live position is read only inside the in-view branch");
			Assert.That(origin.IndexOf("FrozenActorLayer", StringComparison.Ordinal), Is.GreaterThan(viewed), "an unseen target goes to its record only after the branch");
			Assert.That(origin, Does.Contain("fa != null && RememberedUsable(fa) ? fa.CenterPosition : null"));
		}

		[Test]
		public void RememberedRecordsRejectHiddenAndShrouded()
		{
			var engineer = RepoFile(EngineerPath);
			Assert.That(engineer, Does.Contain("static bool RememberedUsable(FrozenActor fa) => FogEngCrateGate.RecordUsable(fa.IsValid, fa.Visible, fa.Hidden, fa.Shrouded);"));
			Assert.That(Member(engineer, "WPos? ObservedOrigin(Actor target)"), Does.Contain("RememberedUsable(fa)"));
			var frozen = Member(engineer, "List<ObservedActor> ObservedEnemies(WPos origin, bool armedOnly)");
			Assert.That(frozen.Substring(frozen.IndexOf("var frozen =", StringComparison.Ordinal)), Does.Contain("RememberedUsable(fa) && !ViewedNow(fa)"));
			Assert.That(frozen, Does.Contain("FrozenActorsInCircle(world, origin, Info.EnemyAvoidanceRadius, true)"), "records shown now only");
		}

		[Test]
		public void TheObservedScanReadsNoHiddenActorLive()
		{
			var scan = Member(RepoFile(EngineerPath), "List<ObservedActor> ObservedEnemies(WPos origin, bool armedOnly)");
			var split = scan.IndexOf("var frozen =", StringComparison.Ordinal);
			Assert.That(split, Is.GreaterThan(0));
			var live = scan.Substring(0, split);
			var frozen = scan.Substring(split);

			Assert.That(live.IndexOf("a.CanBeViewedByPlayer(player)", StringComparison.Ordinal), Is.GreaterThan(0));
			Assert.That(live.IndexOf("a.CanBeViewedByPlayer(player)", StringComparison.Ordinal), Is.LessThan(live.IndexOf("a.Info.HasTraitInfo", StringComparison.Ordinal)), "the visibility test comes before the live Info read");
			Assert.That(live.IndexOf("a.CanBeViewedByPlayer(player)", StringComparison.Ordinal), Is.LessThan(live.IndexOf("player.RelationshipWith(a.Owner)", StringComparison.Ordinal)), "and before the live owner read");
			Assert.That(live.IndexOf("a.CanBeViewedByPlayer(player)", StringComparison.Ordinal), Is.LessThan(live.IndexOf("!a.IsDead", StringComparison.Ordinal)), "and before the live dead flag");
			Assert.That(live, Does.Not.Contain("Read("));
			Assert.That(live, Does.Not.Contain("Judge("));
			Assert.That(frozen, Does.Not.Contain("fa.Actor"), "a record is read from the record only");
			Assert.That(System.Text.RegularExpressions.Regex.IsMatch(frozen, @"(?<![\w.])a\.(Owner|Info|IsDead|IsInWorld)"), Is.False, "no live actor member in the record pass");
			Assert.That(frozen, Does.Contain("player.RelationshipWith(fa.Owner) == PlayerRelationship.Enemy"));
		}

		[Test]
		public void NoEvidenceIsNeverAZeroDefence()
		{
			var engineer = RepoFile(EngineerPath);
			var blocked = Member(engineer, "bool BlockedByEscort(Actor target)");
			Assert.That(blocked, Does.Contain("if (!TryDefenceValue(target, out var defence))\n\t\t\t\treturn true;"), "no evidence: blocked, not undefended");
			Assert.That(Member(engineer, "void ConsiderEscort(IEnumerable<Actor> candidates)"), Does.Contain("if (!TryDefenceValue(t, out var defence))\n\t\t\t\t\tcontinue;"));
			var tryDefence = Member(engineer, "bool TryDefenceValue(Actor target, out int value)");
			Assert.That(tryDefence, Does.Contain("var origin = ObservedOrigin(target);\n\t\t\tif (origin == null)\n\t\t\t\treturn false;"));
			Assert.That(engineer, Does.Not.Contain("= DefenceValue("), "the zero-defaulting call is gone");
			Assert.That(engineer, Does.Contain("WPos? origin = RememberOn ? ObservedOrigin(target) : target.CenterPosition;"), "own value: the live position only with the row off");
			Assert.That(Member(engineer, "int OwnArmedValueNear(Actor target)"), Does.Contain("if (origin == null)\n\t\t\t\treturn 0;"));
		}

		[Test]
		public void TheDefenceSitesKeepTheirLiveTwinForRowOff()
		{
			var engineer = string.Join(" ", RepoFile(EngineerPath).Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
			Assert.That(engineer, Does.Contain("int LiveDefenceValue(Actor target) => world.FindActorsInCircle(target.CenterPosition, Info.EnemyAvoidanceRadius) "
				+ ".Where(u => u.Info.HasTraitInfo<AttackBaseInfo>() && Read(u, out var judged) && player.RelationshipWith(judged) == PlayerRelationship.Enemy) .Sum(CostOf);"));
			Assert.That(engineer, Does.Contain("if (!RememberOn) { value = LiveDefenceValue(target); return true; }"));
			Assert.That(engineer, Does.Contain("static int CostOfInfo(ActorInfo i) => i.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;"));
		}

		[Test]
		public void TheRememberRowStaysTheOnlyFrozenRecordGate()
		{
			// The fix adds no switch: it rides row fog_remember (RememberOn). The old pin counts the frozen-record reads of Read and CanCapture by this exact text, so the scan
			// helpers must not add a third `if (RememberOn && !` site.
			var engineer = RepoFile(EngineerPath);
			Assert.That(engineer.Split("if (RememberOn && !").Length - 1, Is.EqualTo(2));
			Assert.That(engineer, Does.Not.Contain("FogOn ? ObservedOrigin"), "the scans follow RememberOn, not FogOn");
		}

		[Test]
		public void TheRouteAndGuardSitesScanObservedDataAndKeepTheirLiveTwins()
		{
			var raw = RepoFile(EngineerPath);
			var engineer = string.Join(" ", raw.Split((char[])null, StringSplitOptions.RemoveEmptyEntries));

			// Row off: the three old statements, verbatim, in their Live twins.
			Assert.That(engineer, Does.Contain("int LiveGuardingEnemies(Actor capturer, Actor target) => world.FindActorsInCircle(target.CenterPosition, Info.EnemyAvoidanceRadius) "
				+ ".Count(u => u.Info.HasTraitInfo<AttackBaseInfo>() && Judge(u, out var judged) && player.RelationshipWith(judged) == PlayerRelationship.Enemy && capturer.IsTargetableBy(u));"));
			Assert.That(engineer, Does.Contain("foreach (var u in world.FindActorsInCircle(center, Info.EnemyAvoidanceRadius)) if (u.Info.HasTraitInfo<AttackBaseInfo>() && Judge(u, out var judged) "
				+ "&& capturer.Owner.RelationshipWith(judged) == PlayerRelationship.Enemy && capturer.IsTargetableBy(u)) sum += Math.Max(0, Info.EnemyAvoidanceRadius.Length - (center - u.CenterPosition).Length);"));
			Assert.That(engineer, Does.Contain("int LiveSafePathCost(Actor capturer, CPos loc) => world.FindActorsInCircle(world.Map.CenterOfCell(loc), Info.EnemyAvoidanceRadius) "
				+ ".Where(u => Judge(u, out var judged) && capturer.Owner.RelationshipWith(judged) == PlayerRelationship.Enemy && capturer.IsTargetableBy(u)) "
				+ ".Sum(u => Math.Max(WDist.Zero.Length, Info.EnemyAvoidanceRadius.Length - (world.Map.CenterOfCell(loc) - u.CenterPosition).Length));"));

			// Row on: the dispatch reads the row once per call site, the scan origin is a cell centre (Danger, SafePath) or the observed target origin (guards).
			Assert.That(engineer, Does.Contain("return dangerCache[loc] = RememberOn ? ObservedRouteCost(capturer, center, true) : LiveDangerCost(capturer, center);"));
			Assert.That(engineer, Does.Contain("loc => remembered ? ObservedRouteCost(capturer, world.Map.CenterOfCell(loc), false) : LiveSafePathCost(capturer, loc));"), "SafePath keeps its no-prefilter scan");
			Assert.That(Member(raw, "bool TryGuardingEnemies(Actor capturer, Actor target, out int defenders)"), Does.Contain("if (d.Live == null || capturer.IsTargetableBy(d.Live))"),
				"a remembered defender counts as able to target the capturer (conservative)");
			Assert.That(Member(raw, "bool StealthTargetGuarded(Actor capturer, Actor target)"), Does.Contain("if (!TryGuardingEnemies(capturer, target, out var defenders))\n\t\t\t\treturn true;"),
				"no evidence about a stealth target's surroundings: not attempted blind");
			Assert.That(Member(raw, "int ObservedRouteCost(Actor capturer, WPos center, bool armedOnly)"), Does.Contain("(center - d.Position).Length"), "the cost uses the observed position");
		}

		[Test]
		public void NoNewLiveScanCanAppearWithoutAReviewedTwin()
		{
			// Live scans: the five Live statements (LiveDefenceValue, OwnArmedValueNear's own-unit scan, LiveGuardingEnemies, LiveDangerCost, LiveSafePathCost) plus the one
			// ObservedEnemies live pass. A sixth-plus-one scan would read the live world unfiltered.
			var engineer = RepoFile(EngineerPath);
			Assert.That(engineer.Split("FindActorsInCircle(").Length - 1, Is.EqualTo(6));
			Assert.That(engineer, Does.Not.Contain("GuardingEnemies(capturer, target) >"));
		}
	}
}
