#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion


using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class PersonalityBuildSlice1Test
	{
		const string Eco = "build_role.eco";
		const string Production = "build_role.production";

		sealed class TableReader : IBotLearnedKnobs
		{
			public readonly LearnTable Table = new();
			public BuildRoleReadContext Context;
			public int Calls;

			public bool TryResolvePermille(string key, out int permille)
			{
				Calls++;
				return LearnAllBotModule.TryResolve(Table, Context.Personality, key, "own", [],
					Context.Faction, Context.Style, out permille);
			}
		}

		sealed class FractionProvider : IBotBuildOrderKnobs, IBotBuildRoleWeights
		{
			readonly BuildRoleWeights weights = new();
			public TableReader Reader;
			public bool Enabled => true;
			public string OpeningWanted => null;
			public void NotifyQueued(string actorName) { }
			public string CategoryOf(string actorName) => actorName;
			public int KnobMilli(string knob) => 1000;

			public int RoleWeightMilli(string category)
			{
				var key = BuildRoleWeights.KnobFor(category);
				return Reader == null || key == null ? 1000 : weights.Resolve(Reader, Reader.Context, key);
			}
		}

		[TestCase(BuildOrderCategory.Refinery, Eco)]
		[TestCase(BuildOrderCategory.Barracks, Production)]
		[TestCase(BuildOrderCategory.Factory, Production)]
		[TestCase(BuildOrderCategory.Production, Production)]
		[TestCase(BuildOrderCategory.Tech, "build_role.tech")]
		[TestCase(BuildOrderCategory.Defence, "build_role.defence")]
		[TestCase(BuildOrderCategory.Superweapon, "build_role.superweapon")]
		[TestCase(BuildOrderCategory.Power, null)]
		[TestCase(BuildOrderCategory.Conyard, null)]
		[TestCase(BuildOrderCategory.Support, null)]
		[TestCase(BuildOrderCategory.Other, null)] // Silo is classified as other.
		public void RoleUsesOnlyTheRulesCategory(string category, string expected) =>
			Assert.That(BuildRoleWeights.KnobFor(category), Is.EqualTo(expected));

		[Test]
		public void OffMissingAndClassicPreserveBothFractionConsumers()
		{
			Assert.That(new BuildOrderKnobsBotModuleInfo().UseRoleWeights, Is.False);
			var empty = new TableReader();
			CheckFractions(null, 1000, false);
			CheckFractions(new FractionProvider(), 1000, false);
			CheckFractions(new FractionProvider { Reader = empty }, 1000, false);
			Assert.That(empty.Calls, Is.EqualTo(1));
			empty.Table.Install("any", Eco).Global = 1600;
			CheckFractions(new FractionProvider { Reader = empty }, 1400, true);
		}

		[Test]
		public void AWeightBelowNeutralOnlyOrdersAndNeverClosesAChoice()
		{
			var reader = new TableReader();
			reader.Table.Install("any", Eco).Global = 700;
			var provider = new FractionProvider { Reader = reader };
			const string Name = BuildOrderCategory.Refinery;
			Assert.That(BotBuildOrderKnobs.FractionMilli(provider, Name), Is.EqualTo(1000), "the share cap stays open");
			Assert.That(BotBuildOrderKnobs.OrderMilli(provider, Name), Is.EqualTo(700), "the order takes the whole weight");

			var snap = new BaseBuildSnapshot
			{
				FractionMilli = name => BotBuildOrderKnobs.FractionMilli(provider, name),
				OrderMilli = name => BotBuildOrderKnobs.OrderMilli(provider, name)
			};
			Assert.That(BaseBuildPlanCA.CombinedMilli(snap, Name), Is.EqualTo(1000));
			Assert.That(BaseBuildPlanCA.CombinedWeight(snap, Name, 15), Is.EqualTo(15 * 700));
		}

		static void CheckFractions(IBotBuildOrderKnobs provider, int expected, bool admits)
		{
			const string Name = BuildOrderCategory.Refinery;
			var milli = BotBuildOrderKnobs.FractionMilli(provider, Name);
			Assert.That(milli, Is.EqualTo(expected));
			Assert.That(BaseBuilderQueueEvalCA.FractionAdmits(4, 15, milli, 20), Is.EqualTo(admits));
			var snap = new BaseBuildSnapshot
			{
				BuildingCount = 20,
				Owned = new Dictionary<string, int> { [Name] = 4 },
				FractionMilli = name => BotBuildOrderKnobs.FractionMilli(provider, name)
			};
			Assert.That(BaseBuildPlanCA.FractionStageAdmits(snap, Name, 15), Is.EqualTo(admits));
			Assert.That(BaseBuildPlanCA.CombinedMilli(snap, Name), Is.EqualTo(expected));
			Assert.That(BaseBuildPlanCA.CombinedWeight(snap, Name, 15), Is.EqualTo(15 * expected));
		}

		[Test]
		public void CacheTracksSharedReaderContextAndClampsOnlyTheResolvedValue()
		{
			var reader = new TableReader { Context = new BuildRoleReadContext(123, "rush", null, "enemy-a", null) };
			var rush = reader.Table.Install("rush", Eco);
			rush.EnemyFaction["enemy-b"] = 1331;
			rush.Style["boom"] = 1464;
			reader.Table.Install("turtle", Eco).Global = 500;
			var weights = new BuildRoleWeights();

			Assert.That(weights.Resolve(reader, reader.Context, Eco), Is.EqualTo(1000));
			Assert.That(weights.Resolve(reader, reader.Context, Eco), Is.EqualTo(1000));
			Assert.That(reader.Calls, Is.EqualTo(1));
			reader.Context = reader.Context with { Faction = "enemy-b" };
			Assert.That(weights.Resolve(reader, reader.Context, Eco), Is.EqualTo(1100));
			reader.Context = reader.Context with { Style = "boom" };
			Assert.That(weights.Resolve(reader, reader.Context, Eco), Is.EqualTo(LearnAllMath.Resolve(1000, 1000, 1331, 1464)));
			reader.Context = reader.Context with { Personality = "turtle" };
			Assert.That(weights.Resolve(reader, reader.Context, Eco), Is.EqualTo(700));
			reader.Context = reader.Context with { RefreshTick = 124 };
			Assert.That(weights.Resolve(reader, reader.Context, Eco), Is.EqualTo(700));
			Assert.That(reader.Calls, Is.EqualTo(5));

			Assert.That(BotBuildOrderKnobs.Scale(600, 700), Is.EqualTo(420));
			Assert.That(BotBuildOrderKnobs.Scale(1600, 1400), Is.EqualTo(2240));
		}
	}
}
