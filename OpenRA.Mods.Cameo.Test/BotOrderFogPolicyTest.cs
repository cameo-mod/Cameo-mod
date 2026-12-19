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

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class BotOrderFogPolicyTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		sealed class Visibility : IDefaultVisibility
		{
			readonly bool visible;
			public Visibility(bool visible) { this.visible = visible; }
			public bool IsVisible(Actor self, Player byPlayer) => visible;
		}

		static void SetField(object instance, string name, object value)
		{
			var field = instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
				?? throw new MissingFieldException(instance.GetType().FullName, name);
			field.SetValue(instance, value);
		}

		[TestCase(true)]
		[TestCase(false)]
		public void OwnActorStillRequiresTheEnginesVisibilityContract(bool visible)
		{
			var viewer = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
			var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			SetField(actor, "<Owner>k__BackingField", viewer);
			SetField(actor, "<IsInWorld>k__BackingField", true);
			SetField(actor, "defaultVisibility", new Visibility(visible));
			Assert.That(BotOrderSight.CanTarget(viewer, actor), Is.EqualTo(visible));
		}

		[Test]
		public void GenericConditionActivatesAndThenDisablesThePolicy()
		{
			var viewer = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
			var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			SetField(actor, "<Owner>k__BackingField", viewer);
			var info = FieldLoader.Load<BotOrderFogPolicyInfo>(new MiniYaml("", new[]
			{
				new MiniYamlNode("Enabled", "true"),
				new MiniYamlNode("RequiresCondition", "genericbot"),
			}));
			var policy = new BotOrderFogPolicy(actor, info);
			Assert.That(policy.ExactFor(viewer), Is.False, "before activation");
			var observer = ((IObservesVariables)policy).GetVariableObservers().Single();
			observer.Notifier(actor, new Dictionary<string, int> { ["genericbot"] = 1 });
			Assert.That(policy.ExactFor(viewer), Is.True, "generic condition enables the provider");
			observer.Notifier(actor, new Dictionary<string, int> { ["genericbot"] = 0 });
			Assert.That(policy.ExactFor(viewer), Is.False, "loss of the condition restores legacy behavior");
		}

		[TestCase(true, false, false, true, false)]  // explored but fogged enemy
		[TestCase(true, false, true, false, true)]   // one footprint cell visible
		[TestCase(true, true, false, false, true)]   // ally or always-visible exemption
		[TestCase(false, false, false, true, true)]  // fog off, explored
		[TestCase(false, false, true, false, false)] // fog off does not reveal unexplored cells
		public void CellEvidenceFollowsFogAndExemptions(bool fog, bool exempt, bool visible, bool explored, bool expected)
		{
			var method = typeof(BotOrderSight).GetMethod("Admits", BindingFlags.Static | BindingFlags.NonPublic)
				?? throw new MissingMethodException(nameof(BotOrderSight), "Admits");
			Assert.That(method.Invoke(null, new object[] { fog, exempt, visible, explored }), Is.EqualTo(expected));
		}

		[TestCase(PlayerRelationship.Ally, PlayerRelationship.Enemy, true, PlayerRelationship.Ally)]
		[TestCase(PlayerRelationship.Enemy, PlayerRelationship.Ally, true, PlayerRelationship.Ally)]
		[TestCase(PlayerRelationship.Enemy, PlayerRelationship.Ally, false, PlayerRelationship.Enemy)]
		[TestCase(PlayerRelationship.Neutral, PlayerRelationship.Enemy, true, PlayerRelationship.Neutral)]
		public void DisguiseIsRelativeToTheViewer(PlayerRelationship actual, PlayerRelationship apparent, bool disguised, PlayerRelationship expected)
		{
			Assert.That(ExternalBotOrdersManager.ObservableRelationship(actual, apparent, disguised), Is.EqualTo(expected));
		}

		[TestCase(0)]
		[TestCase(1)]
		[TestCase(50)]
		[TestCase(99)]
		[TestCase(100)]
		public void ChanceBoundariesAndLegacyStream(int chance)
		{
			for (var roll = 0; roll < 100; roll++)
			{
				Assert.That(!(roll >= chance), Is.EqualTo(roll < chance));
				Assert.That(!(roll > chance), Is.EqualTo(roll <= chance));
			}

			var legacy = new MersenneTwister(41);
			var off = new MersenneTwister(41);
			var on = new MersenneTwister(41);
			for (var i = 0; i < 200; i++)
			{
				var legacyRoll = legacy.Next(100);
				var offRoll = off.Next(100);
				var onRoll = on.Next(100);
				Assert.That(offRoll, Is.EqualTo(legacyRoll));
				Assert.That(onRoll, Is.EqualTo(legacyRoll));
				Assert.That(offRoll > chance, Is.EqualTo(legacyRoll > chance));
				Assert.That(onRoll >= chance, Is.EqualTo(legacyRoll >= chance));
			}
			Assert.That(off.Next(100), Is.EqualTo(legacy.Next(100)));
		}

		[TestCase(TargetType.Actor, false, false, false, true, "direct_actor_unverified")]
		[TestCase(TargetType.Actor, false, true, false, true, null)]
		[TestCase(TargetType.Actor, true, false, false, true, null)]
		[TestCase(TargetType.Terrain, false, false, false, false, "direct_location_unverified")]
		[TestCase(TargetType.Terrain, false, false, true, false, null)]
		[TestCase(TargetType.FrozenActor, false, true, true, false, "direct_frozen_unverified")]
		[TestCase(TargetType.Invalid, false, false, false, true, "direct_actor_unverified")]
		[TestCase(TargetType.Invalid, false, false, false, false, null)]
		public void DirectTargetsFailClosedUnlessVisible(TargetType type, bool self, bool actorVisible, bool cellVisible, bool hasActor, string expected)
		{
			Assert.That(ExternalBotOrdersManager.DirectTargetRefusal(type, self, actorVisible, cellVisible, hasActor), Is.EqualTo(expected));
		}

		[Test]
		public void BothPathsAreLazyAndLegacyIsKept()
		{
			var engine = Source("engine/ExternalBotOrdersManager.cs");
			Assert.That(engine, Does.Contain("player.PlayerActor.TraitOrDefault<IBotOrderFogPolicy>()"));
			Assert.That(engine, Does.Contain("random.Next(100) >= info.OrderChance : random.Next(100) > info.OrderChance"));
			Assert.That(engine, Does.Contain("random.Next(100) >= entry.Value.Chance : random.Next(100) > entry.Value.Chance"));
			Assert.That(engine, Does.Contain("IsPreferredTarget(issuer, a, info.ValidRelationships, info.ValidTargets, info.InvalidTargets) && IsNotHiddenUnit(issuer, a)"));
			Assert.That(engine, Does.Contain("if (a == null || !a.CanBeViewedByPlayer(self.Owner))"));
			Assert.That(engine, Does.Contain("if (!BotOrderSight.CanTarget(player, a))"));
			Assert.That(engine, Does.Contain("visibility.AlwaysVisibleRelationships.HasRelationship(relationship)"));
			Assert.That(engine, Does.Contain("shroud.FogEnabled ? Admits(true, false, shroud.IsVisible(cell), false) :\n\t\t\t\tAdmits(false, false, false, shroud.IsExplored(cell))"));
			Assert.That(engine, Does.Contain("foreach (var (cell, _) in building.OccupiedCells())\n\t\t\t\t\tif (CellVisible(viewer, cell))"));
			Assert.That(engine, Does.Contain("mobile.FromCell != mobile.ToCell && !mobile.Info.LocomotorInfo.SharesCell && CellVisible(viewer, mobile.FromCell)"));
			Assert.That(engine, Does.Contain("TargetRefused(\"candidate_fogged\")"));
			Assert.That(engine, Does.Contain("type == TargetType.Actor && !isSelf && BotOrderSight.CanTarget(player, target.Actor)"));
			Assert.That(engine, Does.Contain("world.Map.Contains(cell) && BotOrderSight.CellVisible(player, cell)"));
			Assert.That(engine, Does.Contain("TargetType.FrozenActor => \"direct_frozen_unverified\""));
			Assert.That(engine, Does.Contain("(fogPolicy as IBotOrderFogReceipt)?.TargetRefused(refusal);"));
			var yaml = Source("packaging/ai.yaml");
			Assert.That(yaml, Does.Contain("\tBotOrderFogPolicy:\n\t\tRequiresCondition: genericbot\n\t\tEnabled: true"));
			Assert.That(AblationIds.BotOrderFogExact, Is.EqualTo("bot_order_fog_exact"));
		}
	}
}
