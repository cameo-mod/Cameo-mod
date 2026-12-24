#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * Copyright 2015- OpenRA.Mods.AS Developers (see AUTHORS)
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class EngineerBotModuleInfo
	{
		[Desc("Remember one exposed objective for a bounded retry with a free engineer during observed enemy contact.")]
		public readonly bool WaitForBusyCapture = false;
	}

	public partial class EngineerBotModule
	{
		// Target memory only. No engineer, order, passenger or lease until an assignment succeeds.
		sealed record BusyPlan(uint Target, CPos Site, OpenRA.Player Owner, int Deadline, string Pass);

		BusyPlan busyPlan;
		SpyRetryMemo busyCooldown;
		bool exposedAtGate;
		AblationLatch ablateBusyCapture;
		AblationLatch ablateBusyFact;
		IBotArmyBusyProvider busyFeed;
		bool BusyCaptureOn => Info.WaitForBusyCapture && FogOn && Info.MaxExposedRouteCells >= 0 &&
			!ablateBusyCapture.Off(player, AblationIds.EngWaitBusy) && !ablateBusyFact.Off(player, AblationIds.ArmyBusyFact);

		void KeepBusyPlan(Actor target, string pass)
		{
			if (!exposedAtGate || !BusyCaptureOn || busyPlan != null ||
				busyCooldown?.Waiting(target.ActorID, world.WorldTick) == true ||
				!target.CanBeViewedByPlayer(player) || !target.Info.HasTraitInfo<BuildingInfo>() ||
				!Judge(target, out var owner) || owner == null || player.RelationshipWith(owner) != PlayerRelationship.Enemy)
				return;

			busyFeed ??= player.PlayerActor.TraitsImplementing<IBotArmyBusyProvider>().FirstOrDefault();
			if (busyFeed == null)
				return;

			var wait = RefineryLearn.Resolve(RouteRetryKnobs(), "eng.wait_max_ticks", 4500, 1500, 12000);
			busyPlan = new BusyPlan(target.ActorID, target.Location, owner, world.WorldTick + wait, pass);
			LogBusyPlan("waiting", "exposed");
		}

		void EndBusyPlan(string reason)
		{
			LogBusyPlan(reason == "started" ? "assigned" : "ended", reason);
			if (reason != "disabled")
				(busyCooldown ??= new()).Refuse(busyPlan.Target, world.WorldTick, RouteRetryBaseTicksNow(), RouteRetryMaxTicksNow(), Info.LeaseTicks);
			busyPlan = null;
		}

		void CheckBusyDeadline()
		{
			if (busyPlan == null)
				return;

			if (world.WorldTick >= busyPlan.Deadline)
				EndBusyPlan("expired");
			else if (!BusyCaptureOn)
				EndBusyPlan("disabled");
		}

		void RetryBusyPlan(IBot bot, IBotUnitLeases leases, List<TraitPair<CaptureManager>> available, HashSet<WPos> claims)
		{
#if CAMEO_DEV_LOGGING
			using var smartSpan = OpenRA.Mods.CA.Traits.SmartCost.Span("busy_retry");
#endif
			var plan = busyPlan;
			if (plan == null)
				return;

			if (available.Count == 0 || player.Shroud == null || !player.Shroud.IsVisible(plan.Site))
				return;

			var target = world.GetActorById(plan.Target);
			if (target == null || !target.CanBeViewedByPlayer(player) || !Judge(target, out var owner) || owner != plan.Owner ||
				player.RelationshipWith(owner) != PlayerRelationship.Enemy || target.Location != plan.Site ||
				ClaimedByOutrankingAlly(target, claims) || TargetFull(target) || Dormant(target) ||
				target.TraitOrDefault<CaptureManager>() is not { } manager)
			{
				EndBusyPlan("invalid");
				return;
			}

			if (!busyFeed.TryArmyBusy(owner, out var fact) ||
				!EngineerBusyRules.Ready(world.WorldTick, plan.Deadline, fact, plan.Site,
					RefineryLearn.Resolve(RouteRetryKnobs(), "busy.eng_max_age_ticks", 300, 150, 750),
					RefineryLearn.Resolve(RouteRetryKnobs(), "busy.eng_min_cells", 30, 10, 80)) ||
				BlockedByEscort(target))
				return;

			// A waiting target never holds a mover. Consume only an accepted assignment.
			for (var i = 0; i < available.Count; i++)
			{
				var engineer = available[i];
				if (leases?.LeaseOf(engineer.Actor) != null || !CanCapture(engineer.Trait, target, manager) ||
					StealthTargetGuarded(engineer.Actor, target))
					continue;

				if (PriorityAllCandidates(bot, leases, [engineer], [target], 0, busyRetry: true) > 0)
				{
					available.RemoveAt(i);
					EndBusyPlan("started");
				}

				break;
			}
		}

		bool TryBusyDrop(IBot bot, IBotUnitLeases leases, Actor mover, Actor target)
		{
			if (!dropStarted || !UsesDropScheduler || EscortEligible(target) ||
				(capturableTypes.Count > 0 && !capturableTypes.Contains(target.Info.Name.ToLowerInvariant())) ||
				TransportProvider() is not { } provider || !TryOpportunityRun(bot, leases, [mover], target, provider))
				return false;

			OpportunityDrops++;
			TagCapturePass(mover, busyPlan.Pass, true);
			return true;
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void LogBusyPlan(string decision, string reason)
		{
#if CAMEO_DEV_LOGGING
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "engineer")
				.Int("seat", System.Array.IndexOf(world.Players, player)).Str("topic", "capture")
				.Str("pass", busyPlan.Pass).Str("decision", decision).Str("reason", reason)
				.Long("target_id", busyPlan.Target)
				.Int("cx", busyPlan.Site.X).Int("cy", busyPlan.Site.Y).Int("deadline", busyPlan.Deadline)
				.Bool("waiting", decision == "waiting" || decision == "refused").Bool("busy_start", reason == "started").Bool("wait_expired", reason == "expired"));
#endif
		}
	}
}
