#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// LEARN-ALL-02 P1b: the accepted snapshot (deterministic text, damaged = neutral), the provider switch (armed on master for every genericbot tier; the committed snapshot is empty)
	// and the ablation row. The consumer code is untouched: only a new IBotMixLearning provider exists.
	[TestFixture]
	public sealed class LearnAllSnapshotTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");
		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static LearnTable Sample()
		{
			var table = new LearnTable();
			var enemies = new EnemyObservation[] { new("nod"), new("allies", 2) };
			LearnAllTrainer.ApplyGame(table, "g1", "wave_role.frontline", [new SeatObservation("rush", "gdi", enemies, "nod", "boom", 1.0)]);
			LearnAllTrainer.ApplyGame(table, "g2", "wave_role.antiair", [new SeatObservation("turtle", "gdi", [new EnemyObservation("nod")], "nod", null, -1.0)]);
			return table;
		}

		[Test]
		public void TheSnapshotTextRoundTripsEveryField()
		{
			var table = Sample();
			var text = LearnAllSnapshotWriter.Write(table);
			var back = LearnAllSnapshot.ParseText(text);
			Assert.That(LearnAllSnapshotWriter.Write(back), Is.EqualTo(text), "write -> parse -> write is stable");
			Assert.That(back.AppliedGames, Is.EqualTo(table.AppliedGames));
			var a = table.Find("rush", "wave_role.frontline");
			var b = back.Find("rush", "wave_role.frontline");
			Assert.That(b.Global, Is.EqualTo(a.Global));
			Assert.That(b.OwnFaction, Is.EqualTo(a.OwnFaction));
			Assert.That(b.EnemyFaction, Is.EqualTo(a.EnemyFaction));
			Assert.That(b.Style, Is.EqualTo(a.Style));
			Assert.That(back.Resolve("rush", "wave_role.frontline", "gdi", ["nod", "allies"], "nod", "boom"),
				Is.EqualTo(table.Resolve("rush", "wave_role.frontline", "gdi", ["nod", "allies"], "nod", "boom")));
		}

		[Test]
		public void TheWriterIsDeterministicAndSorted()
		{
			var text = LearnAllSnapshotWriter.Write(Sample());
			Assert.That(LearnAllSnapshotWriter.Write(Sample()), Is.EqualTo(text));
			Assert.That(text, Does.StartWith("BotLearnAll:\n\tVersion: 1\n"));
			Assert.That(text.IndexOf("Knob@any__wave_role.antiair", StringComparison.Ordinal), Is.LessThan(text.IndexOf("Knob@any__wave_role.frontline", StringComparison.Ordinal)));
			Assert.That(text.IndexOf("Knob@any__", StringComparison.Ordinal), Is.LessThan(text.IndexOf("Knob@rush__", StringComparison.Ordinal)));
			Assert.That(LearnAllSnapshotWriter.Write(Sample(), includeApplied: false), Does.Not.Contain("Applied"), "the release copy carries no bookkeeping");
		}

		[Test]
		public void ADamagedForeignOrUnversionedFileIsNeutralAndANewerVersionIsReadForItsKnownKeys()
		{
			// LEARN_COUNCIL step 1 (Parse rule): unreadable = no root, a foreign root, a missing, non-integer or below-1 Version. A newer version is no longer empty.
			foreach (var text in new[]
			{
				null, "", "   ", "Other:\n\tVersion: 1\n", "BotLearnAll:\n\tKnob@any__k:\n\t\tGlobal: 1500\n", "BotLearnAll:\n\tVersion: 0\n\tKnob@any__k:\n\t\tGlobal: 1500\n",
				"BotLearnAll:\n\tVersion: -1\n\tKnob@any__k:\n\t\tGlobal: 1500\n", "BotLearnAll:\n\tVersion: x\n\tKnob@any__k:\n\t\tGlobal: 1500\n"
			})
			{
				var table = LearnAllSnapshot.ParseText(text);
				Assert.That(table.Personalities, Is.Empty, "text: " + text);
				Assert.That(table.Resolve("any", "k", "gdi", ["nod"], "nod", null), Is.EqualTo(1000));
				Assert.That(LearnAllSnapshot.TryParseText(text, out var unreadable, out var reason), Is.False, "unreadable: " + text);
				Assert.That(unreadable.Personalities, Is.Empty);
				Assert.That(reason, Is.Not.Empty);
			}

			var newer = LearnAllSnapshot.ParseText("BotLearnAll:\n\tVersion: 2\n\tKnob@any__k:\n\t\tGlobal: 1500\n");
			Assert.That(newer.Find("any", "k").Global, Is.EqualTo(1500), "versions are additive: a newer file is read for its known keys, never an empty table");
			Assert.That(newer.FileVersion, Is.EqualTo(2));
			Assert.That(newer.ExtraCount, Is.EqualTo(0));
		}

		[Test]
		public void AnUnreadableOrOutOfDomainEstimateIsDroppedOrClampedNeverZero()
		{
			var table = LearnAllSnapshot.ParseText("BotLearnAll:\n\tVersion: 1\n\tKnob@any__k:\n\t\tGlobal: banana\n\t\tOwn@gdi: 0\n\t\tEnemy@nod: -5\n\t\tStyle@boom: 99999999\n\t\tEnemy@allies: 30\n");
			var axes = table.Find("any", "k");
			Assert.That(axes.Global, Is.EqualTo(1000), "unreadable = the neutral default");
			Assert.That(axes.OwnFaction, Is.Empty, "zero is dropped, not stored");
			Assert.That(axes.EnemyFaction.ContainsKey("nod"), Is.False);
			Assert.That(axes.Style["boom"], Is.EqualTo(LearnAllMath.StoreMax));
			Assert.That(axes.EnemyFaction["allies"], Is.EqualTo(LearnAllMath.StoreMin));
		}

		static string Knob(string personality, string key, string fields) => $"\tKnob@{personality}__{key}:\n{fields}";

		[TestCase("CrawlMinimumGain", "bb.crawl_minimum_gain")]
		[TestCase("CrawlLossMemory", "bb.crawl_loss_memory")]
		[TestCase("CrawlLossRadius", "bb.crawl_loss_radius")]
		[TestCase("CrawlRankVisits", "bb.crawl_rank_visits")]
		[TestCase("PlaceAnywhereCellsPerTick", "bb.place_anywhere_cells_per_tick")]
		[TestCase("RefinerySitelessHoldTicks", "ref.siteless_hold_ticks")]
		public void LegacyOnlyBlocksKeepTheirValuesAndExistingClamp(string legacy, string canonical)
		{
			var table = LearnAllSnapshot.ParseText("BotLearnAll:\n\tVersion: 1\n" +
				Knob("any", legacy, "\t\tGlobal: 1234\n\t\tOwn@gdi: 1\n\t\tEnemy@nod: 99999999\n\t\tStyle@boom: 1400\n"));
			var axes = table.Find("any", canonical);
			Assert.That(axes.Global, Is.EqualTo(1234));
			Assert.That(axes.OwnFaction["gdi"], Is.EqualTo(LearnAllMath.StoreMin));
			Assert.That(axes.EnemyFaction["nod"], Is.EqualTo(LearnAllMath.StoreMax));
			Assert.That(axes.Style["boom"], Is.EqualTo(1400));
			Assert.That(table.Find("any", legacy), Is.Null);
		}

		[Test]
		public void CanonicalOnlyAndAnUnlistedKnobKeepTheirOriginalMeaning()
		{
			var table = LearnAllSnapshot.ParseText("BotLearnAll:\n\tVersion: 1\n" +
				Knob("any", "bb.crawl_loss_memory", "\t\tGlobal: 1300\n") +
				Knob("any", "CrawlLossMemoryOther", "\t\tGlobal: 1450\n"));
			Assert.That(table.Find("any", "bb.crawl_loss_memory").Global, Is.EqualTo(1300));
			Assert.That(table.Find("any", "CrawlLossMemoryOther").Global, Is.EqualTo(1450));
		}

		[TestCase(1200, false)]
		[TestCase(1200, true)]
		[TestCase(1600, false)]
		[TestCase(1600, true)]
		public void ValidCanonicalEntriesWinAndMissingEntriesUseLegacyInTheSamePersonality(int legacyGlobal, bool canonicalFirst)
		{
			const string Canonical = "bb.crawl_loss_memory";
			const string Legacy = "CrawlLossMemory";
			var current = Knob("any", Canonical, "\t\tGlobal: 1200\n\t\tOwn@gdi: 1350\n");
			var old = Knob("any", Legacy, $"\t\tGlobal: {legacyGlobal}\n\t\tEnemy@nod: 1700\n");
			var rush = Knob("rush", Legacy, "\t\tGlobal: 1800\n\t\tEnemy@nod: 1900\n");
			var table = LearnAllSnapshot.ParseText("BotLearnAll:\n\tVersion: 1\n" + (canonicalFirst ? current + old : old + current) + rush);

			var shared = table.Find("any", Canonical);
			Assert.That(shared.Global, Is.EqualTo(1200));
			Assert.That(shared.OwnFaction["gdi"], Is.EqualTo(1350));
			Assert.That(shared.EnemyFaction["nod"], Is.EqualTo(1700), "the sparse registry block does not discard the old enemy axis");
			Assert.That(table.Find("rush", Canonical).Global, Is.EqualTo(1800));
			Assert.That(table.Find("rush", Canonical).EnemyFaction["nod"], Is.EqualTo(1900));
			Assert.That(table.Find("any", Legacy), Is.Null);
		}

		[TestCase("", false)]
		[TestCase("", true)]
		[TestCase("\t\tGlobal: banana\n\t\tOwn@gdi: 0\n\t\tEnemy@nod: -5\n\t\tStyle@boom:\n", false)]
		[TestCase("\t\tGlobal: banana\n\t\tOwn@gdi: 0\n\t\tEnemy@nod: -5\n\t\tStyle@boom:\n", true)]
		public void EmptyOrInvalidRegistryEntriesDoNotDiscardLegacyValues(string registryFields, bool canonicalFirst)
		{
			const string Canonical = "bb.crawl_loss_memory";
			var current = Knob("any", Canonical, registryFields);
			var old = Knob("any", "CrawlLossMemory", "\t\tGlobal: 1400\n\t\tOwn@gdi: 1500\n\t\tEnemy@nod: 1600\n\t\tStyle@boom: 1700\n");
			var table = LearnAllSnapshot.ParseText("BotLearnAll:\n\tVersion: 1\n" + (canonicalFirst ? current + old : old + current));

			var axes = table.Find("any", Canonical);
			Assert.That(axes.Global, Is.EqualTo(1400));
			Assert.That(axes.OwnFaction["gdi"], Is.EqualTo(1500));
			Assert.That(axes.EnemyFaction["nod"], Is.EqualTo(1600));
			Assert.That(axes.Style["boom"], Is.EqualTo(1700));
		}

		[Test]
		public void ThePersonalityTableWinsAndAnUnknownPersonalityReadsTheGlobalOne()
		{
			var table = LearnAllSnapshot.ParseText("BotLearnAll:\n\tVersion: 1\n\tKnob@any__k:\n\t\tGlobal: 1200\n\tKnob@rush__k:\n\t\tGlobal: 1500\n");
			Assert.That(table.Find("rush", "k").Global, Is.EqualTo(1500));
			Assert.That(table.Find("turtle", "k").Global, Is.EqualTo(1200));
			Assert.That(table.Find(null, "k").Global, Is.EqualTo(1200));
			Assert.That(table.Find("rush", "other"), Is.Null);
		}

		[Test]
		public void TheCommittedSnapshotIsEmptyAndTheModuleIsOffAndInertOnMaster()
		{
			var committed = Source("packaging/learn_all.yaml");
			Assert.That(LearnAllSnapshot.ParseText(committed).Personalities, Is.Empty);

			var ai = Fixture("mcv_deploy_ai.yaml");
			Assert.That(ai, Does.Contain("\tGrantConditionOnBotOwner@learnall:\n\t\tCondition: learn_all\n\t\tBots: easiest, veryeasy, easy, medium, hard, veryhard, brutal, challenger, unbeatable, cameogod, exploit_rush, exploit_turtle, exploit_guerrilla, exploit_expansion, exploit_steamroller, exploit_tech\n"), "ARM-ALL-01: the genericbot tier list; no fransbot grant");
			Assert.That(ai, Does.Not.Contain("Condition: learn_all\n\t\tBots: fransbot"));
			Assert.That(ai, Does.Contain("\tLearnAllBotModule:\n\t\tRequiresCondition: genericbot && learn_all\n"));
			Assert.That(new LearnAllBotModuleInfo().LearnedFile, Is.EqualTo("ai/learned/learn_all.yaml"));
		}

		[Test]
		public void TheGenericReadSeamLivesInTheCaAssemblyAndSwitchOffIsNeutral()
		{
			Assert.That(typeof(OpenRA.Mods.CA.Traits.IBotLearnedKnobs).Assembly, Is.SameAs(typeof(OpenRA.Mods.CA.Traits.IBotMixLearning).Assembly), "visible to the squad manager");

			var code = Source("mods/Cameo/Traits/BotModules/LearnAll/LearnAllBotModule.cs");
			Assert.That(code, Does.Contain("class LearnAllBotModule : ConditionalTrait<LearnAllBotModuleInfo>, IBotMixLearning, IBotLearnedKnobs"));
			Assert.That(code, Does.Contain("if (IsTraitDisabled || string.IsNullOrEmpty(knob) || ablateLearnAll.Off(player, AblationIds.LearnAll))\n\t\t\t\treturn false;"), "off, ablated or empty = false: the consumer keeps its prior");
			Assert.That(Fixture("mcv_deploy_ai.yaml"), Does.Contain("\tGrantConditionOnBotOwner@learnall:\n\t\tCondition: learn_all\n\t\tBots: easiest, veryeasy, easy, medium, hard, veryhard, brutal, challenger, unbeatable, cameogod, exploit_rush, exploit_turtle, exploit_guerrilla, exploit_expansion, exploit_steamroller, exploit_tech\n"), "ARM-ALL-01: the module is armed on the genericbot tiers");
		}

		[Test]
		public void TheGenericReadSeamResolvesExactlyLikeTheTableAndRefusesAnUnknownKnob()
		{
			var table = LearnAllSnapshot.ParseText("BotLearnAll:\n\tVersion: 1\n\tKnob@any__raid.k:\n\t\tGlobal: 1200\n\t\tOwn@gdi: 900\n\t\tEnemy@nod: 1500\n\t\tEnemy@allies: 700\n\t\tStyle@boom: 1100\n\tKnob@rush__raid.k:\n\t\tGlobal: 1300\n");
			string[] enemies = ["nod", "allies"];
			foreach (var personality in new[] { "any", "rush", "turtle", null })
			{
				Assert.That(LearnAllBotModule.TryResolve(table, personality, "raid.k", "gdi", enemies, "nod", out var v), Is.True, personality);
				Assert.That(v, Is.EqualTo(table.Resolve(personality, "raid.k", "gdi", enemies, "nod", null)), "parity with LearnTable.Resolve, personality " + personality);
			}

			Assert.That(LearnAllBotModule.TryResolve(table, "any", "raid.k", "gdi", [], "", out var noEnemies), Is.True);
			Assert.That(noEnemies, Is.EqualTo(table.Resolve("any", "raid.k", "gdi", [], "", null)));

			Assert.That(LearnAllBotModule.TryResolve(table, "any", "no.such.knob", "gdi", enemies, "nod", out var unknown), Is.False, "unknown knob");
			Assert.That(unknown, Is.EqualTo(1000), "neutral out value");
			Assert.That(LearnAllBotModule.TryResolve(table, "any", "", "gdi", enemies, "nod", out _), Is.False);
			Assert.That(LearnAllBotModule.TryResolve(table, "any", null, "gdi", enemies, "nod", out _), Is.False);
			Assert.That(LearnAllBotModule.TryResolve(null, "any", "raid.k", "gdi", enemies, "nod", out _), Is.False);
			Assert.That(LearnAllBotModule.TryResolve(new LearnTable(), "any", "raid.k", "gdi", enemies, "nod", out _), Is.False, "nothing learned = false, not 1000");
		}

		[Test]
		public void TheObservedStyleOfTheMainTargetIsTheFourthAxisAndAnUnseenOrUnknownOneIsTheThreeAxisResult()
		{
			var table = LearnAllSnapshot.ParseText("BotLearnAll:\n\tVersion: 1\n\tKnob@any__raid.k:\n\t\tGlobal: 1200\n\t\tOwn@gdi: 900\n\t\tEnemy@nod: 1500\n\t\tStyle@boom: 2000\n");
			string[] enemies = ["nod"];
			Assert.That(LearnAllBotModule.TryResolve(table, "any", "raid.k", "gdi", enemies, "nod", "boom", out var four), Is.True);
			Assert.That(four, Is.EqualTo(table.Resolve("any", "raid.k", "gdi", enemies, "nod", "boom")), "parity with LearnTable.Resolve (four axes)");
			Assert.That(four, Is.EqualTo(LearnAllMath.Resolve(1200, 900, 1500, 2000)));

			var three = table.Resolve("any", "raid.k", "gdi", enemies, "nod", null);
			Assert.That(three, Is.EqualTo(LearnAllMath.Resolve(1200, 900, 1500, 0)));
			Assert.That(four, Is.Not.EqualTo(three));
			foreach (var unseen in new[] { null, "", "never_learned" })
			{
				Assert.That(LearnAllBotModule.TryResolve(table, "any", "raid.k", "gdi", enemies, "nod", unseen, out var v), Is.True, "style " + unseen);
				Assert.That(v, Is.EqualTo(three), "unseen / unknown style = V3, no fabricated style");
			}

			Assert.That(LearnAllBotModule.TryResolve(table, "any", "raid.k", "gdi", enemies, "nod", out var sixArg), Is.True);
			Assert.That(sixArg, Is.EqualTo(three), "the old six-argument seam is the three-axis result");
			Assert.That(LearnAllBotModule.TryResolve(table, "any", "no.such.knob", "gdi", enemies, "nod", "boom", out _), Is.False, "an unknown knob stays false with a style");
		}

		[Test]
		public void TheStyleProviderSeamIsObservationOnlyAndBothConsumersReadIt()
		{
			var seam = Source("mods/CA/Traits/BotModules/IBotObservedMainTargetStyle.cs");
			Assert.That(seam, Does.Contain("string ObservedStyleOf(OpenRA.Player target);"));
			Assert.That(seam, Does.Contain("OBSERVATION ONLY"));
			Assert.That(typeof(OpenRA.Mods.CA.Traits.IBotObservedMainTargetStyle).Assembly, Is.SameAs(typeof(OpenRA.Mods.CA.Traits.IBotLearnedKnobs).Assembly));

			var code = Source("mods/Cameo/Traits/BotModules/LearnAll/LearnAllBotModule.cs");
			Assert.That(code, Does.Contain("styleProvider?.ObservedStyleOf(target)"));
			Assert.That(code, Does.Contain("mainTarget, mainStyle, out permille)"), "TryResolvePermille reads the style");
			Assert.That(code, Does.Contain("axes.Style.TryGetValue(mainStyle, out var learnedStyle) ? learnedStyle / 1000.0 : 0.0"), "TryRoleValues reads it; unknown = 0 = V3");
		}

		sealed class FakeTarget(OpenRA.Player target) : OpenRA.Mods.CA.Traits.IBotMainTargetProvider
		{
			public OpenRA.Player MainTarget => target;
		}

		sealed class FakeTargetStyle(OpenRA.Player first) : OpenRA.Mods.CA.Traits.IBotObservedMainTargetStyle
		{
			public string ObservedStyleOf(OpenRA.Player target) => target == first ? "rush" : "tech";
		}

		[Test]
		public void TheLiveMainTargetIsTheAuthoritativeOneOrNoneAndNeverADominantFactionFallback()
		{
			// Sol 02 finding 1: the module's live main-target path (MainTargetFaction, used by Refresh for BOTH readers) must give "" when no provider names a target, so the
			// all-enemy aggregate applies exactly like the trainer; PlanBandit's dominant-faction fallback must not be used.
			var token = (OpenRA.Player)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(OpenRA.Player));
			Assert.That(LearnAllBotModule.MainTargetContext([], _ => "nod", null).Faction, Is.EqualTo(""));
			Assert.That(LearnAllBotModule.MainTargetContext([new FakeTarget(null)], _ => "nod", null).Faction, Is.EqualTo(""), "a provider with no target = no target");
			Assert.That(LearnAllBotModule.MainTargetContext([new FakeTarget(null), new FakeTarget(token)], _ => "nod", null).Faction, Is.EqualTo("nod"), "the first non-null target");
			Assert.That(LearnAllBotModule.MainTargetContext([new FakeTarget(token)], _ => null, null).Faction, Is.EqualTo(""), "a Random/hidden pick = no target");

			// The live path end to end: three NOD seats at 1000 and one Allies seat at 16000, no target: the aggregate 2000 (trainer value), not geo(2000, dominant NOD 1000) = 1414.
			var table = LearnAllSnapshot.ParseText("BotLearnAll:\n\tVersion: 1\n\tKnob@any__raid.k:\n\t\tGlobal: 1000\n\t\tEnemy@nod: 1000\n\t\tEnemy@allies: 16000\n");
			string[] players = ["nod", "nod", "nod", "allies"];
			var none = LearnAllBotModule.MainTargetContext([new FakeTarget(null)], _ => "nod", null).Faction;
			Assert.That(LearnAllBotModule.TryResolve(table, "any", "raid.k", "gdi", players, none, out var live), Is.True);
			Assert.That(live, Is.EqualTo(LearnAllMath.Resolve(1000, 1000, 2000, 0)), "no target = the all-enemy aggregate");
			var trained = LearnAllTrainer.SeatEnemyEff(table.Find("any", "raid.k"), [new EnemyObservation("nod", 3), new EnemyObservation("allies", 1)], none);
			Assert.That(live, Is.EqualTo(LearnAllMath.Resolve(1000, 1000, trained, 0)), "train = release");

			var code = Source("mods/Cameo/Traits/BotModules/LearnAll/LearnAllBotModule.cs");
			Assert.That(code, Does.Not.Contain("EnemyFactionOf"), "no dominant-faction fallback in the module");
			Assert.That(code, Does.Contain("return (publicFaction(target) ?? \"\", styleProvider?.ObservedStyleOf(target));"), "faction and style are read in the same refresh generation");
		}

		[Test]
		public void StyleUsesTheSamePlayerEvenWhenThePublicFactionIsUnknownOrUnchanged()
		{
			var first = (OpenRA.Player)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(OpenRA.Player));
			var second = (OpenRA.Player)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(OpenRA.Player));
			var styles = new FakeTargetStyle(first);
			Assert.That(LearnAllBotModule.MainTargetContext([new FakeTarget(first)], _ => "nod", styles), Is.EqualTo(("nod", "rush")));
			Assert.That(LearnAllBotModule.MainTargetContext([new FakeTarget(second)], _ => "nod", styles), Is.EqualTo(("nod", "tech")));
			Assert.That(LearnAllBotModule.MainTargetContext([new FakeTarget(second)], _ => "", styles), Is.EqualTo(("", "tech")));
			Assert.That(LearnAllBotModule.MainTargetContext([], _ => "nod", styles), Is.EqualTo(("", (string)null)));
		}

		[Test]
		public void TheProviderIsTheOnlyNewSeamAndItAnswersNothingWhenOffAblatedOrUnlearned()
		{
			var code = Source("mods/Cameo/Traits/BotModules/LearnAll/LearnAllBotModule.cs");
			Assert.That(code, Does.Contain("if (IsTraitDisabled || role == null || ablateLearnAll.Off(player, AblationIds.LearnAll))"));
			Assert.That(code, Does.Contain("if (axes == null)\n\t\t\t\treturn false;"));
			Assert.That(code, Does.Contain("class LearnAllBotModule : ConditionalTrait<LearnAllBotModuleInfo>, IBotMixLearning"));
			Assert.That(code, Does.Not.Contain("Apply("), "the release reader never steps a table");
			Assert.That(code, Does.Not.Contain("Write("), "and never writes the snapshot");
			Assert.That(OpenRA.Mods.Cameo.Dev.AblationSpec.RegistryIds(), Does.Contain("learn_all"));
		}
	}
}
