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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Support;

namespace OpenRA.Mods.Cameo.Test
{
	// PROD-FIX-02 B (PT1213_PROD_AUDIT_01 section 4, design note 625d139c; row defence_queue_first_copies_01). A split defence queue also walks S5 and offers
	// there the listed first copies that are no armed defence (superweapon hosts, gap generators); S4 and S9 keep the armed defences. The stage table, the
	// roll and the trait kind are tested directly, the world wiring and the arm by pins.
	[TestFixture]
	public sealed class DefenceQueueFirstCopies01Test
	{
		const string Dir = "mods/CA/Traits/BotModules/BotModuleLogic/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static readonly HashSet<string> NonArmed = new(StringComparer.Ordinal) { "chrono", "gapgen" };

		static BaseBuildSnapshot Snap(bool on, Dictionary<string, int> owned, bool defenceQueue = true) => new()
		{
			Bank = 5000,
			DefenceQueue = defenceQueue,
			QueueSplit = true,
			Owned = owned,
			InFlight = new Dictionary<string, int>(),
			BuildingCount = 10,
			Fractions = new[]
			{
				new KeyValuePair<string, int>("chrono", 1), new KeyValuePair<string, int>("gun", 10),
				new KeyValuePair<string, int>("gapgen", 1), new KeyValuePair<string, int>("unweighted", 0),
			},
			StageSource = stage => stage == BaseBuildStage.S5CoreOnce ? new[] { "concrete" } : null,
			CoreOnceListedOnly = true,
			DefenceFirstCopies = on,
			DefenceQueueFirstCopyKind = on ? (Func<string, bool>)NonArmed.Contains : null,
		};

		static List<string> S5Names(BaseBuildSnapshot s) =>
			BaseBuildPlanCA.StageCandidates(BaseBuildStage.S5CoreOnce, s, new MersenneTwister(7)).Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();

		[Test]
		public void TheSplitDefenceQueueWalksS5OnlyWithTheFlag()
		{
			Assert.That(QueueStageSplit.Allowed(BaseBuildStage.S5CoreOnce, true, true), Is.False, "off: S4, S9 and S10 only, as before");
			Assert.That(QueueStageSplit.Allowed(BaseBuildStage.S5CoreOnce, true, true, true), Is.True);
			foreach (var stage in new[] { BaseBuildStage.S2ExpansionRefinery, BaseBuildStage.S6PassiveIncome, BaseBuildStage.S7RefineryPerField, BaseBuildStage.S8ProductionCycle })
				Assert.That(QueueStageSplit.Allowed(stage, true, true, true), Is.False, "the flag opens S5 only, " + stage);

			foreach (var stage in new[] { BaseBuildStage.S4AntiRush, BaseBuildStage.S9ExtraDefence, BaseBuildStage.S10Fractions })
				Assert.That(QueueStageSplit.Allowed(stage, true, true, true), Is.True, "the defence stages stay, " + stage);

			Assert.That(QueueStageSplit.Allowed(BaseBuildStage.S5CoreOnce, true, false, true), Is.True, "the building queue walks S5 either way");
			Assert.That(QueueStageSplit.Allowed(BaseBuildStage.S4AntiRush, true, false, true), Is.False, "the flag never opens S4 on the building queue");
			Assert.That(QueueStageSplit.Allowed(BaseBuildStage.S5CoreOnce, false, true, false), Is.True, "no split = every stage");
		}

		[Test]
		public void OnTheDefenceQueueS5OffersTheListedNonArmedFirstCopiesOnly()
		{
			var none = new Dictionary<string, int>();
			Assert.That(S5Names(Snap(true, none)), Is.EqualTo(new[] { "chrono", "gapgen" }), "never the armed gun, the weight-0 entry or the unlisted fallback");
			Assert.That(S5Names(Snap(false, none)), Is.Empty, "off: nothing on the defence queue, as before");
			Assert.That(S5Names(Snap(true, new Dictionary<string, int> { ["chrono"] = 1 })), Is.EqualTo(new[] { "gapgen" }), "a first copy only");
		}

		[Test]
		public void TheBuildingQueueS5IsUnchanged()
		{
			var none = new Dictionary<string, int>();
			Assert.That(S5Names(Snap(true, none, defenceQueue: false)), Is.EqualTo(S5Names(Snap(false, none, defenceQueue: false))));
			Assert.That(S5Names(Snap(false, none, defenceQueue: false)), Is.EqualTo(new[] { "chrono", "gapgen", "gun" }), "the roll offers every listed first copy");
		}

		[Test]
		public void TheKindIsANonArmedBuildingWithoutAStageOfItsOwn()
		{
			Assert.That(DefenceQueueFirstCopyCA.Kind(true, false, false, false), Is.True);
			Assert.That(DefenceQueueFirstCopyCA.Kind(false, false, false, false), Is.False, "not a building");
			Assert.That(DefenceQueueFirstCopyCA.Kind(true, true, false, false), Is.False, "an armed defence: S4 and S9");
			Assert.That(DefenceQueueFirstCopyCA.Kind(true, false, true, false), Is.False, "a wall or fake");
			Assert.That(DefenceQueueFirstCopyCA.Kind(true, false, false, true), Is.False, "a yard, refinery, power plant or silo");
		}

		[Test]
		public void TheWiringReadsTraitsAndIsBehindTheRow()
		{
			var plan = Source(Dir + "BaseBuildPlanCA.cs");
			Assert.That(plan, Does.Contain("if (!snapshot.ColonyStage(stage) && !QueueStageSplit.Allowed(stage, snapshot.QueueSplit, snapshot.DefenceQueue, snapshot.DefenceFirstCopies))\n\t\t\t\t\tcontinue;"));
			Assert.That(Source(Dir + "BuildingPickArbiter.cs"), Does.Contain("if (!s.ColonyStage(stage) && !QueueStageSplit.Allowed(stage, s.QueueSplit, s.DefenceQueue, s.DefenceFirstCopies))"), "the closed rows follow the walk");

			var pipeline = Source(Dir + "BaseBuilderQueueManagerCA.Pipeline01.cs");
			Assert.That(pipeline, Does.Contain("if (s.QueueSplit && s.DefenceQueue && DefenceQueueFirstCopiesOn)"), "only a split defence queue; a Shared queue keeps today's walk");

			var defence = Source(Dir + "BaseBuilderQueueManagerCA.Pipeline01Defence.cs");
			Assert.That(defence, Does.Contain("!ablateDefenceQueueFirstCopies.Off(player, AblationIds.DefenceQueueFirstCopies01)"));
			Assert.That(defence, Does.Contain("armedDefence: IsArmedDefenceInfo(info),"));
			Assert.That(defence, Does.Contain("ownStage: info.HasTraitInfo<BaseBuildingInfo>() || info.HasTraitInfo<RefineryInfo>() || info.HasTraitInfo<StoresPlayerResourcesInfo>()"),
				"traits, no fixed type list (USER 12-13)");
			Assert.That(AblationIds.DefenceQueueFirstCopies01, Is.EqualTo("defence_queue_first_copies_01"));

			var info = new BaseBuilderBotModuleCAInfo();
			Assert.That(info.DefenceQueueFirstCopies, Is.False, "off in code");
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tEconState: true\n"));
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tDefenceQueueFirstCopies: true\n"), "armed in the @generic block");
		}

		[Test]
		public void TheSuperweaponTemplateCarriesTheMarker()
		{
			// PROD-FIX-02 A: the superweapon hosts reach S5 through the template; SemanticTechTier reads the same marker.
			Assert.That(Source("packaging/defaults.yaml"), Does.Contain("^Superweapon:\n\tBotSuperweapon:\n"));
			Assert.That(Source("packaging/ai.yaml"), Does.Not.Contain("SemanticSuperweaponTypes"), "the fixed list is gone");
		}
	}
}
