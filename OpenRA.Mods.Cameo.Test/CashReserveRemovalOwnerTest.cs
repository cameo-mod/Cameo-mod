#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.GameRules;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class CashReserveRemovalOwnerTest
	{
		const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

		static FieldInfo Field<T>(string name)
		{
			// World's settable members are auto-properties (LEAK_CUT_01), so fall back to the backing field.
			var field = typeof(T).GetField(name, Instance) ?? typeof(T).GetField($"<{name}>k__BackingField", Instance);
			Assert.That(field, Is.Not.Null, $"{typeof(T).Name}.{name}");
			return field;
		}

		static void Mount<T>(T target, string name, object value) => Field<T>(name).SetValue(target, value);

		static ArmyFirstBotModule ArmyFirst(bool on, int bank, int reserve, bool paused, int minimumArmy = 0)
		{
			// Use a real player, cash account, trait table and queue. Seed the
			// last-scan fields so the production vote isolates each decision.
			var game = new SuperweaponPlugLimitLifecycleTest.Fixture();
			Mount(game.World, nameof(World.WorldActor), game.PlayerActor);
			game.Resources.Cash = bank;
			game.Resources.Resources = 0;
			var info = new ArmyFirstBotModuleInfo();
			Mount(info, nameof(ArmyFirstBotModuleInfo.RemoveSavingCashHolds), on);
			Mount(info, nameof(ArmyFirstBotModuleInfo.MinArmyUnitsBeforeBuildings), minimumArmy);
			var limits = new BotLimitsInfo();
			Mount(limits, nameof(BotLimitsInfo.ProductionCashReserve), reserve);
			Mount(limits, nameof(BotLimitsInfo.ArmyShareTargetPermille), 500);
			var module = new ArmyFirstBotModule(info, new ActorInitializer(game.PlayerActor, new TypeDictionary()));
			Mount(module, "player", game.Player);
			Mount(module, "playerResources", game.Resources);
			Mount(module, "cashBook", new CashBook(game.PlayerActor));
			Mount(module, "botLimits", new BotLimits(game.PlayerActor, limits));
			Mount(module, "paused", paused);
			Mount(module, "hasUnitProducer", true);
			((ArmyShareCA)Field<ArmyFirstBotModule>("share").GetValue(module)).Refresh(5000, 0, 0, 0);
			return module;
		}

		[TestCase(false, true)]
		[TestCase(true, false)]
		public void OwnerVoteRetiresTheCashPoorLatch(bool on, bool expectedHold)
		{
			var module = ArmyFirst(on, bank: 400, reserve: 0, paused: true);
			var owner = (IBotRequestPauseBuildingProduction)module;
			var pick = new ActorInfo("cash_fixture_building", new BuildingInfo());
			// Opening admission bypasses the General projected reserve and share.
			Assert.That(owner.PausesBuilding(pick, false, RecoverySpendPolicyCA.Admission.OpeningOrEssential, 200),
				Is.EqualTo(expectedHold));
		}

		[TestCase(false, true)]
		[TestCase(true, false)]
		public void OwnerVoteRetiresTheCommittedReserve(bool on, bool expectedHold)
		{
			var module = ArmyFirst(on, bank: 1200, reserve: 1000, paused: false);
			var owner = (IBotRequestPauseBuildingProduction)module;
			var pick = new ActorInfo("cash_fixture_building", new BuildingInfo());
			Assert.That(owner.PausesBuilding(pick, false, RecoverySpendPolicyCA.Admission.General, 400),
				Is.EqualTo(expectedHold));
		}

		[TestCase(false)]
		[TestCase(true)]
		public void OwnerVotePreservesTheArmyCountAndEssentialDecisions(bool on)
		{
			var module = ArmyFirst(on, bank: 3000, reserve: 0, paused: false, minimumArmy: 2);
			var owner = (IBotRequestPauseBuildingProduction)module;
			var pick = new ActorInfo("cash_fixture_building", new BuildingInfo());
			var admission = RecoverySpendPolicyCA.Admission.OpeningOrEssential;
			Assert.That(owner.PausesBuilding(pick, false, admission, 200), Is.True);
			Assert.That(owner.PausesBuilding(pick, true, admission, 200), Is.False);
		}

		[TestCase(false, false, false, 0, true, TestName = "ProgressiveQueueAllowsZeroBank")]
		[TestCase(true, false, false, 399, false, TestName = "PayUpFrontRequiresFullCash")]
		[TestCase(true, false, false, 400, true, TestName = "PayUpFrontAllowsExactCash")]
		[TestCase(false, true, false, 399, false, TestName = "InstantPlacementRequiresCashOnOrdinaryProducer")]
		[TestCase(false, true, false, 400, true, TestName = "InstantPlacementAllowsExactCash")]
		[TestCase(false, true, true, 0, true, TestName = "BuilderUnitAllowsProgressiveInstantPlacement")]
		[TestCase(true, true, true, 399, false, TestName = "PayUpFrontStillBindsBuilderUnit")]
		public void NativePaymentAdmission(bool upfront, bool instant, bool builderUnit, int bank, bool admitted)
		{
			var game = new SuperweaponPlugLimitLifecycleTest.Fixture();
			var producer = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			Mount(producer, nameof(Actor.Info), builderUnit
				? new ActorInfo("cash_fixture_producer", new BuilderUnitInfo())
				: new ActorInfo("cash_fixture_producer"));
			typeof(Actor).GetProperty(nameof(Actor.Owner), Instance).SetValue(producer, game.Player);
			var queueInfo = new ProductionQueueInfo();
			Mount(queueInfo, nameof(ProductionQueueInfo.PayUpFront), upfront);
			var queue = new ProductionQueue(new ActorInitializer(producer, new TypeDictionary()), queueInfo);
			var item = instant ? new ActorInfo("cash_fixture_item", new BuildingInfo(), new InstantlyPlacedInfo())
				: new ActorInfo("cash_fixture_item");
			Assert.That(CashLedger.AdmitWithoutSaving(queue, item, bank, 400), Is.EqualTo(admitted));
		}
	}
}
