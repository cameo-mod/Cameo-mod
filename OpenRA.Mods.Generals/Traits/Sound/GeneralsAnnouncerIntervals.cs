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

using System.Collections.Generic;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	/// <summary>When the two lines are due, without the world (tested on its own). Times are ticks, 30 to a retail second.</summary>
	public static class GeneralsAnnouncerRules
	{
		public static bool LowPowerDue(bool low, int tick, int? lastSaid, int interval)
		{
			return low && (lastSaid == null || tick - lastSaid.Value >= interval);
		}
	}

	/// <summary>Retail says "insufficient funds" once per refused click (TimeBetweenChecksMS 0). Production here pays as it goes, so a click while broke
	/// is said but never within the click gap of the last line, and production running dry by itself at most once per dry gap however many queues are dry.</summary>
	public sealed class GeneralsFundsClock
	{
		readonly int clickGap;
		readonly int dryGap;
		int? lastLine;
		bool wasDry;
		int lastQueued;

		public GeneralsFundsClock(int clickGap, int dryGap)
		{
			this.clickGap = clickGap;
			this.dryGap = dryGap;
		}

		/// <summary>Called once a tick. broke: no money at all. dry: some queue cannot pay. queued: items in all queues (it grows when the player clicks).</summary>
		public bool Due(int tick, bool broke, bool dry, int queued)
		{
			var clicked = broke && queued > lastQueued;
			var ranDry = dry && !wasDry;
			lastQueued = queued;
			wasDry = dry;

			var since = lastLine == null ? int.MaxValue : tick - lastLine.Value;
			if (!(clicked && since >= clickGap) && !(ranDry && since >= dryGap))
				return false;

			lastLine = tick;
			return true;
		}
	}

	[TraitLocation(SystemActors.Player)]
	[Desc("The two announcer lines whose rate is a field of Player traits every side shares, at retail Zero Hour's rate for the listed factions only:",
		"low power at most every 120 seconds (Eva.ini LowPower TimeBetweenChecksMS 120000), and insufficient funds at the player's click while broke",
		"or when production runs dry. The shared traits' fields are not changed.")]
	public class GeneralsAnnouncerIntervalsInfo : TraitInfo, Requires<PowerManagerInfo>, Requires<PlayerResourcesInfo>
	{
		[Desc("Factions (internal names) that get these rates.")]
		public readonly HashSet<string> Factions = [];

		[Desc("Ticks between two low power lines: 3600 is retail's 120 seconds (Eva.ini TimeBetweenChecksMS 120000) at 30 ticks a second.")]
		public readonly int LowPowerInterval = 3600;

		[Desc("Shortest ticks from the last insufficient funds line to one for the player's click: retail's ExpirationTimeMS 5000.")]
		public readonly int ClickGap = 150;

		[Desc("Shortest ticks between lines for production running dry by itself. Our own number: retail pays at the click and never runs dry.")]
		public readonly int DryGap = 900;

		[NotificationReference("Speech")]
		[Desc("Speech notification played when there is no money.")]
		public readonly string InsufficientFundsNotification = "InsufficientFunds";

		public override object Create(ActorInitializer init) { return new GeneralsAnnouncerIntervals(this); }
	}

	public class GeneralsAnnouncerIntervals : ITick, INotifyCreated
	{
		// a fifth of a second: soon enough for a spoken line, and the queues are not read every tick
		const int CheckInterval = 5;

		readonly GeneralsAnnouncerIntervalsInfo info;
		PowerManager power;
		PlayerResources resources;
		PowerManagerInfo powerInfo;
		bool active;
		bool sayPower;
		int? lastPowerLine;
		readonly GeneralsFundsClock funds;

		public GeneralsAnnouncerIntervals(GeneralsAnnouncerIntervalsInfo info)
		{
			this.info = info;
			funds = new GeneralsFundsClock(info.ClickGap, info.DryGap);
		}

		void INotifyCreated.Created(Actor self)
		{
			active = info.Factions.Contains(self.Owner.Faction.InternalName);
			if (!active)
				return;

			power = self.Trait<PowerManager>();
			resources = self.Trait<PlayerResources>();
			powerInfo = self.Info.TraitInfo<PowerManagerInfo>();

			// the shared trait stops saying it for this player, and this one takes over at retail's rate
			sayPower = power.PlayLowPowerNotification;
			power.PlayLowPowerNotification = false;
		}

		void ITick.Tick(Actor self)
		{
			// sound only: nothing here changes the game
			if (!active || self.Owner != self.World.LocalPlayer)
				return;

			var tick = self.World.WorldTick;
			if (tick % CheckInterval != 0)
				return;

			var rules = self.World.Map.Rules;
			if (sayPower && GeneralsAnnouncerRules.LowPowerDue(power.PowerState != PowerState.Normal, tick, lastPowerLine, info.LowPowerInterval))
			{
				Game.Sound.PlayNotification(rules, self.Owner, "Speech", powerInfo.SpeechNotification, self.Owner.Faction.InternalName);
				TextNotificationsManager.AddTransientLine(self.Owner, powerInfo.TextNotification);
				lastPowerLine = tick;
			}

			var broke = resources.GetCashAndResources() <= 0;
			var queued = 0;
			var dry = false;
			foreach (var pair in self.World.ActorsWithTrait<ProductionQueue>())
			{
				var queue = pair.Trait;
				if (pair.Actor.Owner != self.Owner || !queue.Enabled)
					continue;

				foreach (var _ in queue.AllQueued())
					queued++;

				if (!broke || dry)
					continue;

				var item = queue.CurrentItem();
				dry = item != null && !item.Done && !item.Paused && item.RemainingCost > 0;
			}

			// the same line id as the shared one, so the engine's queue merges the two when both ask at once
			if (funds.Due(tick, broke, dry, queued))
				Game.Sound.PlayNotification(rules, self.Owner, "Speech", info.InsufficientFundsNotification, self.Owner.Faction.InternalName);
		}
	}
}
