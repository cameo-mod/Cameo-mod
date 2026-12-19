#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class UnitBuilderBotModuleCA
	{
		long servicePass, serviceCashBeforeBypass;
		string serviceVerdict;
		bool serviceBypass;

		bool ServicePopulation(ProductionQueue queue) =>
			DecisionLogOn && queue.Actor.Owner == player &&
			ServiceCategory(queue.Info.Type, Info.UnitQueues, Info.UpgradeServiceQueues);

		internal static bool ServiceCategory(string type, string[] units, string[] served) =>
			Array.IndexOf(units, type) >= 0 && Array.IndexOf(served, type) >= 0;

		UpgradeIdleWindow ServiceWindow(ProductionQueue queue) =>
			ServicePopulation(queue) ? (F0TallyOf(queue).Service ??= new UpgradeIdleWindow()) : null;

		// First veto per candidate per slot pass. These are counts, independent of the F0 clock.
		internal enum ServiceVeto { Policy, Registry, Pause, Points, Unlock, Cash, Army, Preexisting, SameVisit }

		internal sealed class UpgradeIdleWindow
		{
			enum Bucket { IssuedBypass, Ordered, Unselected, Unknown, Mixed, Cash, Held, Unobserved, Tail, NoVisit }

			static readonly string[] Fields =
			[
				"ticks_paygo_bypass_issued", "ticks_ordered", "ticks_bypass_unselected", "ticks_unknown",
				"ticks_mixed", "ticks_unaffordable", "ticks_held", "ticks_unobserved", "ticks_after_last_visit", "ticks_no_visit"
			];

			static readonly string[] VetoFields =
			[
				"service_policy", "service_registry", "service_pause", "service_points", "service_unlock",
				"service_cash", "service_army", "preexisting_paid_conflicts", "same_visit_slot_conflicts"
			];

			readonly int[] pending = new int[Fields.Length];
			readonly int[] window = new int[Fields.Length];
			readonly int[] vetoes = new int[VetoFields.Length];
			int cursor = -1;
			bool visited;
			// Occupancy comes from the existing snapshot traversal, including parallel queues.
			public long BusyPass = -1;
			int visits, candidates, offers, orders, bypassOffers, bypassIssued;
			bool empty, cash, held, opaque, bypass, issued, issuedBypass;

			public void Begin(bool observedEmpty)
			{
				visits++;
				empty = observedEmpty;
				cash = held = opaque = bypass = issued = issuedBypass = false;
			}

			public void Candidate() => candidates++;

			public void Reject(ServiceVeto veto)
			{
				vetoes[(int)veto]++;
				if (veto == ServiceVeto.Cash)
					cash = true;
				else
					held = true;
			}

			public void Gate(string reason, bool paidStarted)
			{
				Reject(reason switch
				{
					UpgradeGateCA.CashFloor => ServiceVeto.Cash,
					UpgradeGateCA.OneAtATime => paidStarted ? ServiceVeto.SameVisit : ServiceVeto.Preexisting,
					_ => ServiceVeto.Army
				});
			}

			public void Offer(bool bypassed)
			{
				offers++;
				if (bypassed)
				{
					bypass = true;
					bypassOffers++;
				}
			}

			public void NoChoice(int offered)
			{
				if (offered == 0)
					return;

				// Pause, limits and duplicate exclusion are opaque inside the chooser.
				opaque = true;
			}

			public void Issued(bool bypassed)
			{
				orders++;
				issued = true;
				if (bypassed)
				{
					issuedBypass = true;
					bypassIssued++;
				}
			}

			Bucket Reason()
			{
				if (!empty)
					return Bucket.Unobserved;
				if (issuedBypass)
					return Bucket.IssuedBypass;
				if (issued)
					return Bucket.Ordered;
				if (bypass)
					return Bucket.Unselected;
				if (opaque || (!cash && !held))
					return Bucket.Unknown;
				if (cash && held)
					return Bucket.Mixed;

				return cash ? Bucket.Cash : Bucket.Held;
			}

			// A tied visit contributes events only. Queue completion is not observed here.
			public void End(int tick)
			{
				if (cursor < 0 || tick < cursor)
					return;

				pending[(int)Reason()] += tick - cursor;
				cursor = tick;
				visited = true;
			}

			public void SampleQueue(IdleQueueF0CA.QueueTally tally, int now, IdleQueueF0CA.QueueState state)
			{
				var before = tally.EmptyBuildable;
				var previous = tally.LastTick;
				tally.Sample(now, state);
				if (now > previous)
					Sample(now, tally.EmptyBuildable - before);
			}

			// Called only on an advancing F0 sample. A disabled or busy interval discards every pending bucket.
			void Sample(int tick, int delta)
			{
				if (cursor >= 0 && delta > 0)
				{
					pending[(int)(visited ? Bucket.Tail : Bucket.NoVisit)] += tick - cursor;
					for (var i = 0; i < window.Length; i++)
						window[i] += pending[i];
				}

				Array.Clear(pending);
				cursor = tick;
				visited = false;
			}

			public void Append(BotDecisionLine line)
			{
				for (var i = 0; i < window.Length; i++)
					line.Int(Fields[i], window[i]);
				for (var i = 0; i < vetoes.Length; i++)
					line.Int(VetoFields[i], vetoes[i]);

				line.Int("service_visits", visits).Int("service_candidates", candidates).Int("service_offers", offers)
					.Int("service_orders", orders).Int("bypass_offers", bypassOffers).Int("bypass_unselected", bypassOffers - bypassIssued);
				Array.Clear(window);
				Array.Clear(vetoes);
				visits = candidates = offers = orders = bypassOffers = bypassIssued = 0;
			}
		}
	}
}
#endif
