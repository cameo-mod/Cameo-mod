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
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Mods.Common.Traits;
using ModularBot = OpenRA.Mods.Cameo.Traits.ModularBot;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class InfiltrationMissionDeltaTest
	{
		const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;

		sealed class Routes : IInfiltratorRoute
		{
			public string Approach, Exit;
			public int ExitCalls;

			public bool TryRoute(Actor mover, Locomotor locomotor, Actor target, out IReadOnlyList<CPos> path, out string refusal)
			{
				path = new[] { default(CPos) };
				refusal = Approach;
				return refusal == null;
			}

			public bool TrySafeExit(Actor mover, Locomotor locomotor, CPos approach, CPos home, out string refusal)
			{
				ExitCalls++;
				refusal = Exit;
				return refusal == null;
			}
		}

		[Test]
		public void AlternatingObjectivesKeepIndependentBackoff()
		{
			var memo = new SpyRetryMemo();
			memo.Refuse(1, 0, 5, 40, 80);
			memo.Refuse(2, 1, 5, 40, 80);
			memo.Refuse(1, 5, 5, 40, 80);
			Assert.That(memo.Waiting(2, 5), Is.True);
			Assert.That(memo.Waiting(2, 6), Is.False);
			Assert.That(memo.Waiting(1, 14), Is.True);
			Assert.That(memo.Waiting(1, 15), Is.False);
			memo.Refuse(1, 100, 5, 40, 80);
			Assert.That(memo.Waiting(1, 105), Is.False);
		}

		[TestCase("deferred:call_cap")]
		[TestCase("deferred:expansion_budget")]
		[TestCase("deferred:overrun_wait")]
		public void EitherLegCanDeferWithoutARefusal(string reason)
		{
			var routes = new Routes { Approach = reason };
			SpyRouteOutcome Check() => InfiltrationRules.CheckRoute(routes, null, null, null, default, out _, out _);
			Assert.That(Check(), Is.EqualTo(SpyRouteOutcome.Deferred));
			Assert.That(routes.ExitCalls, Is.Zero);
			routes.Approach = null;
			routes.Exit = reason;
			Assert.That(Check(), Is.EqualTo(SpyRouteOutcome.Deferred));
			routes.Exit = "refused:no_path";
			Assert.That(Check(), Is.EqualTo(SpyRouteOutcome.Refused));
			routes.Exit = null;
			Assert.That(Check(), Is.EqualTo(SpyRouteOutcome.Ready));
		}

		[Test]
		public void ExploredStructureDeniedBySharedSightNeverReadsOwner()
		{
			// Terra owns footprint geometry. An uninitialized actor traps any premature owner read.
			var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			var calls = 0;
			Func<OpenRA.Player, Actor, bool> fogged = (_, candidate) =>
			{
				Assert.That(candidate, Is.SameAs(actor));
				calls++;
				return false;
			};
			var check = typeof(EngineerBotModule).GetMethod("CurrentlyEnemy", Static);
			Assert.That(check.Invoke(null, new object[] { actor, null, fogged }), Is.False);
			Assert.That(calls, Is.EqualTo(1));
			Assert.That(check.Invoke(null, new object[] { actor, null, null }), Is.False);
		}

		[Test]
		public void ExactQueuedInstanceIsWithdrawnWhenMissionLosesMover()
		{
			var module = typeof(EngineerBotModule);
			var job = Activator.CreateInstance(module.GetNestedType("SpyMission", BindingFlags.NonPublic), true);
			var order = (Order)RuntimeHelpers.GetUninitializedObject(typeof(Order));
			Order queued = null;
			Action<Order> queue = item => queued = item;
			module.GetMethod("QueueSpyOrder", Static).Invoke(null, new object[] { order, job, queue });
			Assert.That(queued, Is.SameAs(order));
			var bot = (ModularBot)RuntimeHelpers.GetUninitializedObject(typeof(ModularBot));
			var gate = typeof(ModularBot).GetMethod("GateEvaluate", BindingFlags.Instance | BindingFlags.NonPublic);
			var plan = gate.Invoke(bot, new object[] { nameof(EngineerBotModule), false, queued, null });
			Assert.That(plan.GetType().GetProperty("Withdrawn").GetValue(plan), Is.True);
		}

		[Test]
		public void OffKeepsOriginalCaptureClaimAndSkipsSpyVisits()
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null);
			var source = File.ReadAllText(Path.Combine(dir.FullName, "OpenRA.Mods.Cameo/Traits/BotModules/EngineerBotModule.cs"));
			Assert.That(source, Does.Contain("job == EngineerJob.Capture && MissionCoreOn(leases)"));
			Assert.That(source, Does.Contain(": BotUnitLeases.TryClaim(leases, engineer, LeaseOwner, PurposeOf(job), Info.LeaseTicks)"));
			Assert.That(source, Does.Contain("if (Info.SpyPolicy && Info.SharedMissionCore)"));
			Assert.That(source, Does.Contain("bot.QueueOrder(order);"));
		}
	}
}
