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
using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits
{
	// One outstanding decision per player module. No polling of actors or queues.
	internal sealed class PowerSettlement
	{
		internal readonly record struct Facts(int Supply, int Demand, int Gain, int Factor, int Margin, uint Producer);
		readonly LearnEpisodes<Facts> episodes = new();
		readonly LearnEpisodes<Facts>.Channel factor, margin;
		string plant;
		uint episode;
		bool placed, increased;
		long peakDemand;
		int due;
		public bool Active => plant != null;

		// LEARN-SIGNAL-PRODUCERS-02: how episodes ended without a sign, split by cause.
		internal int CensoredByReceipt, CensoredBySample, CensoredAtBegin, CensoredNoSign, CensoredBySuccessor;

		public PowerSettlement()
		{
			factor = episodes.Register(PowerArbiter.FactorKnob, 4);
			margin = episodes.Register(PowerArbiter.MarginKnob, 4);
		}

		public void Cancel(int tick)
		{
			episodes.Close(0, tick, 0);
			plant = null;
		}

		void Censor(int tick, ref int cause)
		{
			if (Active)
				cause = LearnRule.Add(cause, 1);

			Cancel(tick);
		}

		public void Begin(int tick, int horizon, int grace, string item, Facts f, bool clean)
		{
			Censor(tick, ref CensoredBySuccessor);
			factor.Observe(true);
			margin.Observe(true);
			var ratio = ((long)f.Demand * f.Factor + 999) / 1000;
			var additive = (long)f.Demand + f.Margin;
			if (ratio == additive)
			{
				// Neither key has exclusive responsibility.
				factor.Reject();
				margin.Reject();
				CensoredAtBegin = LearnRule.Add(CensoredAtBegin, 1);
				return;
			}

			var owner = ratio > additive ? factor : margin;
			if (!clean || item == null || f.Producer == 0 || f.Gain <= 0 || f.Supply < f.Demand || f.Demand <= 0 ||
				f.Supply > Math.Max(ratio, additive) || f.Factor < PowerArbiter.HardFloorFactorPermille ||
				f.Margin < PowerArbiter.HardFloorMargin || tick > int.MaxValue - horizon)
			{
				owner.Reject();
				CensoredAtBegin = LearnRule.Add(CensoredAtBegin, 1);
				return;
			}

			plant = item;
			episode = 0;
			placed = increased = false;
			peakDemand = f.Demand;
			due = tick + horizon;
			episodes.Start(0, owner, tick, (long)due + grace, f);
		}

		public void Receipt(int tick, string item, uint producer, uint id, BotQueueTransitionKind kind, bool valid, uint birth)
		{
			if (!Active || item != plant || !episodes.TryRead(0, out var start, out var f))
				return;

			if (!valid || producer != f.Producer || tick < start || id == 0 || tick >= due ||
				kind is BotQueueTransitionKind.Cancelled or BotQueueTransitionKind.Removed or BotQueueTransitionKind.CancelOrdered)
				Censor(tick, ref CensoredByReceipt);
			else if (kind == BotQueueTransitionKind.Queued && episode == 0)
				episode = id;
			else if (episode != id || kind == BotQueueTransitionKind.Queued || placed)
				Censor(tick, ref CensoredByReceipt);
			else if (kind == BotQueueTransitionKind.Placed)
			{
				if (birth == 0)
					Censor(tick, ref CensoredByReceipt);
				else
					placed = true;
			}
		}

		public void Sample(int tick, int supply, int demand, bool outage)
		{
			if (!Active || !episodes.TryRead(0, out _, out var f))
				return;

			// A loss, competing supply or disappearing load spoils the counterfactual.
			if (outage || demand < peakDemand || (supply != (long)f.Supply + f.Gain && (increased || supply != f.Supply)))
			{
				Censor(tick, ref CensoredBySample);
				return;
			}

			peakDemand = demand;
			increased |= supply > f.Supply;
			if (tick < due)
				return;

			var sign = 0;
			if (placed && increased)
			{
				var ratioBinds = ((long)f.Demand * f.Factor + 999) / 1000 > (long)f.Demand + f.Margin;
				var atFloor = PowerArbiter.HardFloorTarget(f.Demand,
					ratioBinds ? PowerArbiter.HardFloorFactorPermille : f.Factor,
					ratioBinds ? f.Margin : PowerArbiter.HardFloorMargin);
				// Equality still orders under T8. Only a strictly skipped start can unwind an excess.
				if (supply < demand)
					sign = 1;
				else if (f.Supply > atFloor && peakDemand < f.Supply)
					sign = -1;
			}

			if (sign == 0)
				CensoredNoSign = LearnRule.Add(CensoredNoSign, 1);

			episodes.Close(0, tick, sign);
			plant = null;
		}

		public void Collect(in LearnGameEnd end, ICollection<LearnSignal> into, string seat)
		{
			episodes.Collect(end, into, seat);
			if (seat != null)
				Log.Write("debug", $"M9-03-CENSOR seat={seat} tick={end.Ticks} receipt={CensoredByReceipt} sample={CensoredBySample} " +
					$"begin={CensoredAtBegin} no_sign={CensoredNoSign} successor={CensoredBySuccessor}");
		}
	}

	public partial class BaseBuilderBotModuleCA : IBotLearnSignals
	{
		PowerSettlement learnPower;

		internal void NotePowerDecision(ActorInfo item, uint producer)
		{
			if (hardFloorCensusTick != world.WorldTick || !hardFloorPlantIssued || PlayerPower == null)
				return;

			var power = PowerArbiter.PowerChange(item);
			var clean = !hardFloorQueuedBuildings.ContainsKey(item.Name) && hardFloorProjectionKnown && hardFloorSupply == PlayerPower.PowerProvided &&
				hardFloorDemand == PlayerPower.PowerDrained && hardFloorReservedDrain == 0 && power.Demand == 0 &&
				power.Supply > 0 && power.Supply <= int.MaxValue && PlayerPower.PowerOutageRemainingTicks == 0;
			learnPower ??= new PowerSettlement();
			learnPower.Begin(world.WorldTick, 3 * SpendIncomeWindowTicks, PowerRescueReadyGraceTicks, item.Name,
				new PowerSettlement.Facts(PlayerPower.PowerProvided, PlayerPower.PowerDrained, (int)Math.Min(int.MaxValue, power.Supply),
					Math.Max(PowerArbiter.HardFloorFactorPermille, powerTargetFactorPermille),
					Math.Max(PowerArbiter.HardFloorMargin, powerTargetMargin), producer), clean);
		}

		internal void PowerReceipt(in BotQueueTransition t)
		{
			learnPower?.Receipt(t.Tick, t.ItemId, t.ProducerActorId, t.EpisodeId, t.Kind, t.PlayerActive && t.ProducerLive == true, t.PlacedActorId);
		}

		void IBotLearnSignals.CollectLearnSignals(in LearnGameEnd end, ICollection<LearnSignal> into)
		{
			learnPower?.Collect(end, into, CameoTelemetry.Enabled(world) ? player.InternalName : null);
			learnProdCap?.Collect(end, into, CameoTelemetry.Enabled(world) ? player.InternalName : null);
		}
	}
}
#endif
