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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// CIVIL-GARRISON-01 (USER playtest 12-07, 1v1 Nuclear Winter: the neutral civilian garrisons were never taken). The BDL showed GarrisonDefenseBotModule on with zero orders
	/// (it mans OWN buildings only), GarrisonContestBotModule off (its condition garrison_contest was granted to fransbot only) and the CA loader off (yielded to the two).
	/// The grant now covers every genericbot tier except noob, and the module has its ablation row.
	/// </summary>
	[TestFixture]
	public sealed class CivilGarrison01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string[] Grant()
		{
			var m = Regex.Match(Source("packaging/ai.yaml"), @"GrantConditionOnBotOwner@garrisoncontest:\n\t\tCondition: garrison_contest\n\t\tBots: ([^\n]+)\n");
			Assert.That(m.Success, Is.True, "the garrison_contest grant");
			return m.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
		}

		[Test]
		public void TheGrantCoversEveryGenericbotTierBelowNoobAndNotClassic()
		{
			var bots = Grant();
			var tiers = new[]
			{
				"easiest", "veryeasy", "easy", "medium", "hard", "veryhard", "brutal", "challenger", "unbeatable", "cameogod",
				"exploit_rush", "exploit_turtle", "exploit_guerrilla", "exploit_expansion", "exploit_steamroller", "exploit_tech",
			};
			Assert.That(bots, Does.Contain("fransbot"), "the old arm stays");
			foreach (var tier in tiers)
				Assert.That(bots, Does.Contain(tier), tier);
			Assert.That(bots.Any(b => b.Contains("classic", StringComparison.OrdinalIgnoreCase)), Is.False);
		}

		[Test]
		public void TheModuleKeepsItsSwitchTheLoaderStillYieldsAndTheRowGatesTheScan()
		{
			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml, Does.Contain("RequiresCondition: genericbot && garrison_contest"));
			Assert.That(yaml, Does.Contain("RequiresCondition: classicbot || (genericbot && !garrison_contest && !cn2_garrison_defense)"));
			Assert.That(AblationIds.GarrisonContest, Is.EqualTo("gc_garrison_contest"));
			var src = Source("mods/Cameo/Traits/BotModules/GarrisonContestBotModule.cs");
			Assert.That(src, Does.Contain("if (ablateGarrisonContest.Off(player, AblationIds.GarrisonContest))\n\t\t\t\treturn;"));
		}

		[Test]
		public void TheTwoPerPassScansAreTraitIndexedNotWorldWide()
		{
			var src = Source("mods/Cameo/Traits/BotModules/GarrisonContestBotModule.cs");
			// SHARED-INDEX-02 slice 2: the anchor reads the shared own-asset index when it is armed; its fallback is still the Building trait list, never the whole world.
			Assert.That(src, Does.Contain("var buildings = OwnBuildingsOrWalk()"), "the frontier anchor");
			Assert.That(src, Does.Contain("return (IEnumerable<Actor>)ownAssetsReader.OfOrNull(OwnAssetClass.Building) ?? world.ActorsHavingTrait<Building>();"), "the fallback is trait-indexed");
			Assert.That(src, Does.Contain("var capable = world.ActorsHavingTrait<Garrisoner>()"), "the walker pool");
			Assert.That(src, Does.Not.Contain("var pool = world.Actors\n"), "no world-wide owner scan is left");
		}

		[Test]
		public void TheContestNeverReadsTheLiveStateOfAnUnseenGarrison()
		{
			var src = Source("mods/Cameo/Traits/BotModules/GarrisonContestBotModule.cs");
			Assert.That(src, Does.Not.Contain("Shroud.IsExplored").And.Not.Contain("shroud.IsExplored"), "explored is not seen");
			Assert.That(src, Does.Contain("a.CanBeViewedByPlayer(player)"));
			Assert.That(src, Does.Contain("player.FrozenActorLayer"));
		}

		[Test]
		public void TheLiveCapacityCheckDoesNotCountTheOccupantsTwice()
		{
			// CHATGPT S6 F1: Garrisonable.HasSpace(weight) already adds TotalWeight and the reserved weight, so passing TotalWeight again double counted.
			var src = Source("mods/Cameo/Traits/BotModules/GarrisonContestBotModule.cs");
			Assert.That(src, Does.Contain("garrisonable.HasSpace(used + extra)"));
			Assert.That(src, Does.Not.Contain("TotalWeight"), "the engine call adds the occupants itself");
		}

		[Test]
		public void TheCandidateSetComesFromTheSeenAndTheRememberedNeverFromTheLiveListOfAnUnseenBuilding()
		{
			// CHATGPT S6 fog P0: a building destroyed while unseen must stay a candidate (its frozen record) until the seat looks again.
			// Seen buildings are the only live reads; every other candidate is a frozen record under fog (Visible = under fog, record is the knowledge).
			var src = Source("mods/Cameo/Traits/BotModules/GarrisonContestBotModule.cs");
			Assert.That(src, Does.Contain("FrozenActorsInCircle(world, world.Map.CenterOfCell(anchorCell)"), "remembered candidates come from the frozen layer");
			Assert.That(src, Does.Contain("if (!fa.Visible || listed.Contains(fa.ID))"), "only records under fog, never a record of a building in view");
			Assert.That(src, Does.Contain("if (!a.CanBeViewedByPlayer(player))\n\t\t\t\t\tcontinue;"), "the live list is read only for buildings in view");
			Assert.That(src, Does.Contain("Target.FromFrozenActor(garrison.Frozen)"), "the claim of a remembered building is ordered on its record");
			Assert.That(src, Does.Not.Contain("observed[a.ActorID]"), "no live-actor candidate map is left");
		}

		static GarrisonContestRules.ClaimOutcome Closed(bool inView, Func<bool> liveGone, Func<bool> liveEnemy, bool hasMemory = true, bool memoryEnemy = false,
			bool superseded = false, bool timedOut = false, bool anyInside = false, bool ownedByUs = false, bool walkersLost = false) =>
			GarrisonContestRules.ClaimTerminal(superseded, timedOut, anyInside, ownedByUs, walkersLost, inView, liveGone, liveEnemy, hasMemory, memoryEnemy);

		[Test]
		public void AnUnseenBuildingsHiddenOutcomeNeverChangesTheClaimClosedResult()
		{
			// CHATGPT S7 terminal fog P0, two-world: the SAME observations (building out of view, last-known record shows it neutral) in worlds whose HIDDEN outcome differs
			// (still standing neutral / destroyed / captured by the enemy). The live readers throw: the rule must never touch them out of view. Identical outcome => identical cooldowns.
			var worlds = new[] { (Gone: false, Enemy: false), (Gone: true, Enemy: false), (Gone: false, Enemy: true) };
			var outcomes = new List<GarrisonContestRules.ClaimOutcome>();
			foreach (var hidden in worlds)
			{
				var reads = 0;
				outcomes.Add(Closed(false, () => { reads++; return hidden.Gone; }, () => { reads++; return hidden.Enemy; }));
				Assert.That(reads, Is.EqualTo(0), "the hidden state of an unseen building was read: " + hidden);
			}

			Assert.That(outcomes[0], Is.EqualTo(GarrisonContestRules.ClaimOutcome.Unknown));
			Assert.That(outcomes, Is.All.EqualTo(outcomes[0]), "same observations, different hidden outcome => identical result");
			Assert.That(GarrisonContestRules.BleedsContest(outcomes[0]), Is.False, "no streak and no cooldown change for an unseen outcome");

			// No record at all is the same: unknown, neutral.
			var noRecord = Closed(false, () => true, () => true, hasMemory: false);
			Assert.That(noRecord, Is.EqualTo(GarrisonContestRules.ClaimOutcome.Unknown));
			Assert.That(GarrisonContestRules.BleedsContest(noRecord), Is.False);
		}

		[Test]
		public void OwnWalkersLostOutOfViewStillBleedWhateverTheHiddenState()
		{
			// Code Monkey FIX on e1e9eac62: the death of OWN walkers is observed knowledge. Out of view, same observations (walkers lost, nobody inside), hidden worlds differ:
			// the outcome is LostUnits in all of them (it bleeds, as the old code did), and the live readers are never called.
			var worlds = new[] { (Gone: false, Enemy: false), (Gone: true, Enemy: false), (Gone: false, Enemy: true) };
			foreach (var hidden in worlds)
			{
				var reads = 0;
				var outcome = Closed(false, () => { reads++; return hidden.Gone; }, () => { reads++; return hidden.Enemy; }, walkersLost: true);
				Assert.That(outcome, Is.EqualTo(GarrisonContestRules.ClaimOutcome.LostUnits), hidden.ToString());
				Assert.That(reads, Is.EqualTo(0), "the hidden state of an unseen building was read: " + hidden);
				Assert.That(GarrisonContestRules.BleedsContest(outcome), Is.True);
			}

			// A walker inside is still Done, and an enemy owner seen earlier still wins over a lost walker (observed ownership).
			Assert.That(Closed(false, () => true, () => true, anyInside: true, walkersLost: true), Is.EqualTo(GarrisonContestRules.ClaimOutcome.Done));
			Assert.That(Closed(false, () => true, () => true, memoryEnemy: true, walkersLost: true), Is.EqualTo(GarrisonContestRules.ClaimOutcome.ContestLost));
			// No walker lost and nothing seen is still Unknown and neutral.
			Assert.That(Closed(false, () => true, () => true, walkersLost: false), Is.EqualTo(GarrisonContestRules.ClaimOutcome.Unknown));
		}

		[Test]
		public void ASeenOutcomeAndOwnUnitsStillDecideTheClaimAndOnlyBleedsBackOff()
		{
			Func<bool> never = () => throw new InvalidOperationException("must not be read");

			// In view the live state is read: the three worlds now differ, as they should.
			Assert.That(Closed(true, () => true, never), Is.EqualTo(GarrisonContestRules.ClaimOutcome.TargetGone));
			Assert.That(Closed(true, () => false, () => true), Is.EqualTo(GarrisonContestRules.ClaimOutcome.ContestLost));
			Assert.That(Closed(true, () => false, () => false), Is.EqualTo(GarrisonContestRules.ClaimOutcome.LostUnits));

			// Out of view an ENEMY owner seen earlier is knowledge, not a leak.
			Assert.That(Closed(false, never, never, memoryEnemy: true), Is.EqualTo(GarrisonContestRules.ClaimOutcome.ContestLost));

			// Own units: a walker inside or our own building is Done even unseen; the own timeout is Stuck; superseded outranks the rest.
			Assert.That(Closed(false, never, never, anyInside: true), Is.EqualTo(GarrisonContestRules.ClaimOutcome.Done));
			Assert.That(Closed(false, never, never, ownedByUs: true), Is.EqualTo(GarrisonContestRules.ClaimOutcome.Done));
			Assert.That(Closed(false, never, never, timedOut: true), Is.EqualTo(GarrisonContestRules.ClaimOutcome.Stuck));
			Assert.That(Closed(false, never, never, superseded: true, timedOut: true), Is.EqualTo(GarrisonContestRules.ClaimOutcome.Superseded));

			foreach (var bleeds in new[] { GarrisonContestRules.ClaimOutcome.LostUnits, GarrisonContestRules.ClaimOutcome.Stuck, GarrisonContestRules.ClaimOutcome.ContestLost })
				Assert.That(GarrisonContestRules.BleedsContest(bleeds), Is.True, bleeds.ToString());
			foreach (var neutral in new[] { GarrisonContestRules.ClaimOutcome.Done, GarrisonContestRules.ClaimOutcome.TargetGone, GarrisonContestRules.ClaimOutcome.Superseded, GarrisonContestRules.ClaimOutcome.Unknown })
				Assert.That(GarrisonContestRules.BleedsContest(neutral), Is.False, neutral.ToString());
		}

		[Test]
		public void TheTerminalReasonIsReadThroughTheRuleAndTheLiveActorOnlyInsideTheInViewReaders()
		{
			// Source pin (stopgap beside the rule test): the module may not branch on the live actor's death or owner directly.
			var src = Source("mods/Cameo/Traits/BotModules/GarrisonContestBotModule.cs");
			Assert.That(src, Does.Contain("GarrisonContestRules.ClaimTerminal(superseded, timedOut, anyInside, ownedByUs, walkersLost, inView,"));
			Assert.That(src, Does.Contain("walkersLost |= w.IsDead || !w.IsInWorld;"), "own walker losses feed the outcome");
			Assert.That(src, Does.Contain("player.Shroud.IsVisible(claimCell.Value)"), "in view = the claimed cell is visible now");
			Assert.That(src, Does.Contain("() => actor == null || actor.IsDead,\n\t\t\t\t() => actor.Owner.RelationshipWith(player) == PlayerRelationship.Enemy,"), "the live readers are lazy lambdas");
			Assert.That(src, Does.Not.Contain("else if (actor == null || actor.IsDead)"), "no direct live branch on an unseen building");
			Assert.That(src, Does.Contain("TargetCell = claimCell,"), "the card records the claimed cell, not the live actor's location");
			Assert.That(src, Does.Contain("GarrisonContestRules.BleedsContest(outcome)"));
		}
	}
}
