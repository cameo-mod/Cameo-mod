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
using OpenRA.Activities;
using OpenRA.Mods.CA.Activities;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class NestedChargedAttackTest
	{
		sealed class Parent : Activity { public override bool Tick(Actor self) => false; }

		static void Set(Activity activity, string field, object value)
		{
			var f = typeof(Activity).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)
				?? throw new MissingFieldException(nameof(Activity), field);
			f.SetValue(activity, value);
		}

		static Activity Charged(ActivityState state)
		{
			var charged = (Activity)RuntimeHelpers.GetUninitializedObject(typeof(AttackCharged));
			Set(charged, "<State>k__BackingField", state);
			return charged;
		}

		static bool Nested(Activity root)
		{
			var method = typeof(AttackFrontalCharged).GetMethod("HasActiveNestedCharge", BindingFlags.Static | BindingFlags.NonPublic)
				?? throw new MissingMethodException(nameof(AttackFrontalCharged), "HasActiveNestedCharge");
			return (bool)method.Invoke(null, new object[] { root });
		}

		[TestCase(ActivityState.Active, true)]
		[TestCase(ActivityState.Queued, false)]
		[TestCase(ActivityState.Canceling, false)]
		[TestCase(ActivityState.Done, false)]
		public void OnlyAnActiveChildCounts(ActivityState state, bool expected)
		{
			var root = new Parent();
			Set(root, "childActivity", Charged(state));
			Assert.That(Nested(root), Is.EqualTo(expected));
			Assert.That(Nested(root), Is.EqualTo(root.ActivitiesImplementing<AttackCharged>().Any(a => a.State == ActivityState.Active)));
		}

		[Test]
		public void NestedActiveChildCountsButQueuedNextDoesNot()
		{
			var root = new Parent();
			var middle = new Parent();
			Set(root, "childActivity", middle);
			Set(middle, "childActivity", Charged(ActivityState.Active));
			Set(middle, "nextActivity", Charged(ActivityState.Queued));
			Assert.That(Nested(root), Is.True);
			Assert.That(Nested(root), Is.EqualTo(root.ActivitiesImplementing<AttackCharged>().Any(a => a.State == ActivityState.Active)));
			Set(middle, "childActivity", null);
			Assert.That(Nested(root), Is.False);
			Assert.That(Nested(root), Is.EqualTo(root.ActivitiesImplementing<AttackCharged>().Any(a => a.State == ActivityState.Active)));
		}

		[Test]
		public void OwnerConditionEnablesAndDisablesOnlyTheNestedPath()
		{
			var info = FieldLoader.Load<AttackFrontalChargedInfo>(new MiniYaml("", new[]
			{
				new MiniYamlNode("NestedChargedCondition", "bot-charged-fix"),
			}));
			var trait = (AttackFrontalCharged)RuntimeHelpers.GetUninitializedObject(typeof(AttackFrontalCharged));
			typeof(AttackFrontalCharged).GetField("Info", BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly).SetValue(trait, info);
			typeof(ConditionalTrait<AttackBaseInfo>).GetField("Info").SetValue(trait, info);
			var enabled = typeof(AttackFrontalCharged).GetField("nestedChargedEnabled", BindingFlags.Instance | BindingFlags.NonPublic);
			var observer = trait.GetVariableObservers().Single();
			observer.Notifier(null, new Dictionary<string, int> { ["bot-charged-fix"] = 1 });
			Assert.That(enabled.GetValue(trait), Is.EqualTo(true));
			observer.Notifier(null, new Dictionary<string, int> { ["bot-charged-fix"] = 0 });
			Assert.That(enabled.GetValue(trait), Is.EqualTo(false));
		}

		[Test]
		public void NestedPathIsOnlyEnabledAfterExistingGuards()
		{
			var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods", "CA", "Traits", "Attack", "AttackFrontalCharged.cs")).Replace("\r\n", "\n");
			Assert.That(source, Does.Contain("if (IsTraitDisabled || IsTraitPaused)\n\t\t\t\treturn;"));
			Assert.That(source, Does.Contain("if (!IsAiming && ChargeLevel == 0)\n\t\t\t\treturn;"));
			Assert.That(source, Does.Contain("self.CurrentActivity is AttackCharged || self.CurrentActivity is AttackMoveActivity || self.CurrentActivity is Hunt || self.CurrentActivity is HuntCA"));
			Assert.That(source, Does.Contain("var delta = charging ? Info.ChargeRate : -Info.DischargeRate;"));
			Assert.That(source, Does.Contain("ChargeLevel = (ChargeLevel + delta).Clamp(0, requiredChargeLevel);"));
			Assert.That(source, Does.Contain("if (!charging)\n\t\t\t\tshotsFired = 0;"));
			Assert.That(source, Does.Contain("base.Tick(self);"));
			Assert.That(source, Does.Contain("!legacyAttack && !reloading && IsAiming && nestedChargedEnabled"));
			Assert.That(source, Does.Contain("!ablateNestedCharged.Off(self.Owner, AblationIds.NestedChargedAttack)"));
			Assert.That(source, Does.Contain("&& (!isTurning || (isTurning && ChargeLevel > 0 && !Info.LosesChargeWhileTurning));"));
			Assert.That(source, Does.Contain("public readonly BooleanExpression NestedChargedCondition = null;"));
		}
	}
}
