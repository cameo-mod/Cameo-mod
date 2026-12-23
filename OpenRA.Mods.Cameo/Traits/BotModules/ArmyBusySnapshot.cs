#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public static class ArmyBusyRule
	{
		public readonly record struct Bars(int Share, int Value, int MaxAge, int Contact, int Hold, int Radius);
		public readonly record struct Top(uint Witness, CPos Cell, int Value, int Seen);
		public readonly record struct State(Top Group, CPos FixedPoint, int HeldFrom, BotArmyBusyFact? Fact);

		public static bool Read(State state, int now, int maxAge, out BotArmyBusyFact fact)
		{
			fact = default;
			if (state.Fact is not BotArmyBusyFact known || now < known.SeenTick || now - known.SeenTick > maxAge)
				return false;

			fact = known with { Age = now - known.SeenTick };
			return true;
		}

		// A gap can age an existing fact, but it cannot manufacture contact or complete a hold.
		public static State Step(State old, Top top, int remembered, long friendly, int now, Bars bars)
		{
			if (remembered <= 0)
				return default;

			if (top.Value == 0)
			{
				if (!Read(old, now, bars.MaxAge, out var aged))
					return default;

				var share = Share(aged.Value, remembered);
				return share < bars.Share || aged.Value < bars.Value ? default :
					old with { Fact = aged with { SharePermille = share } };
			}

			var ratio = Share(top.Value, remembered);
			if (top.Seen != now || top.Value < bars.Value || ratio < bars.Share)
				return default;

			var same = old.Group.Value > 0 && old.Group.Witness == top.Witness &&
				old.Group.Seen <= now && now - old.Group.Seen <= bars.MaxAge;
			var stationary = same && (top.Cell - old.FixedPoint).LengthSquared <= bars.Radius * bars.Radius;
			var point = stationary ? old.FixedPoint : top.Cell;
			var from = stationary ? old.HeldFrom : now;
			var contact = friendly * 100 >= (long)top.Value * bars.Contact;
			var since = same && old.Fact.HasValue ? old.Fact.Value.SinceTick : now;
			BotArmyBusyFact? fact = contact || now - from >= bars.Hold
				? new BotArmyBusyFact(top.Cell, top.Value, ratio, since, now, 0, contact) : null;
			return new State(top, point, from, fact);
		}

		static int Share(int value, int remembered) => (int)Math.Min(int.MaxValue, 1000L * value / remembered);
	}

	// A tracker cluster can contain several enemies. Count only the part that belongs to the denominator's owner.
	public sealed class ArmyBusyParts
	{
		readonly Dictionary<(uint Owner, int Cluster), (long X, long Y, int N, int Value, uint Witness)> portions = new();
		readonly Dictionary<uint, ArmyBusyRule.Top> largest = new();

		public void Clear()
		{
			portions.Clear();
			largest.Clear();
		}

		public void Add(int cluster, uint owner, uint unit, CPos cell, int value)
		{
			if (value <= 0)
				return;

			var key = (owner, cluster);
			var part = portions.GetValueOrDefault(key);
			part.X += cell.X;
			part.Y += cell.Y;
			part.Witness = part.N == 0 ? unit : Math.Min(part.Witness, unit);
			part.N++;
			part.Value += value;
			portions[key] = part;
		}

		public void Finish(int tick)
		{
			foreach (var pair in portions)
			{
				var part = pair.Value;
				var owner = pair.Key.Owner;
				var best = largest.GetValueOrDefault(owner);
				if (part.Value > best.Value || (part.Value == best.Value && part.Witness < best.Witness))
					largest[owner] = new ArmyBusyRule.Top(part.Witness, new CPos((int)(part.X / part.N), (int)(part.Y / part.N)), part.Value, tick);
			}
		}

		public ArmyBusyRule.Top For(uint owner) => largest.GetValueOrDefault(owner);
	}

	// Collect during the normal actor and threat passes. Keep cells and numbers, never actors.
	internal sealed class ArmyBusySnapshot
	{
		readonly OpenRA.Player self;
		readonly IBotLearnedKnobs knobs;
		readonly Dictionary<CPos, long> friendly = new();
		readonly ArmyBusyParts groups = new();
		readonly Dictionary<OpenRA.Player, ArmyBusyRule.State> states = new();
		readonly HashSet<OpenRA.Player> allies = new();
		int maxAge;

		internal ArmyBusySnapshot(OpenRA.Player player)
		{
			self = player;
			knobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
		}

		internal void Member(int cluster, BotThreatTracker.Unit u) => groups.Add(cluster, u.OwnerId, u.UnitId, u.Cell, u.BusyValue);

		internal void Begin()
		{
			groups.Clear();
			friendly.Clear();
			allies.Clear();
			foreach (var p in self.World.Players)
				if (CrawlParityTeam.CountsAsTeamAlly(p == self, MasterAiBotModule.IsEligible(p), p.WinState,
					self.RelationshipWith(p), p.RelationshipWith(self)))
					allies.Add(p);
		}

		internal void Friendly(Actor a)
		{
			if (a.Owner != self && (!allies.Contains(a.Owner) || !a.CanBeViewedByPlayer(self)))
				return;

			if (MasterAiBotModule.IsCombatUnit(a))
				friendly[a.Location] = friendly.GetValueOrDefault(a.Location) + MasterAiBotModule.Value(a);
		}

		int Read(string key, int prior, int min, int max) => RefineryLearn.Resolve(knobs, key, prior, min, max);

		internal void Publish(int tick, Dictionary<OpenRA.Player, EnemyProfile> profiles)
		{
			var bars = new ArmyBusyRule.Bars(Read("busy.min_share_permille", 500, 300, 900), Read("busy.min_value", 1500, 500, 6000),
				Read("busy.max_age_ticks", 300, 150, 900), Read("busy.contact_share_pct", 30, 10, 100),
				Read("busy.hold_ticks", 300, 150, 1500), Read("busy.contact_cells", 12, 6, 30));
			maxAge = bars.MaxAge;
			groups.Finish(tick);

			foreach (var enemy in self.World.Players)
			{
				var old = states.GetValueOrDefault(enemy);
				var seen = profiles.TryGetValue(enemy, out var profile) && enemy.WinState == WinState.Undefined ? profile.ArmyValue : 0;
				if (seen <= 0 && old.Group.Value == 0)
					continue;

				var top = seen > 0 ? groups.For(enemy.PlayerActor.ActorID) : default;
				long contact = 0;
				if (top.Value >= bars.Value && top.Value * 1000L >= (long)seen * bars.Share)
					foreach (var cell in friendly)
						if ((cell.Key - top.Cell).LengthSquared <= bars.Radius * bars.Radius)
							contact += cell.Value;

				var next = ArmyBusyRule.Step(old, top, seen, contact, tick, bars);
				states[enemy] = next;
				Note(enemy, old.Fact, next.Fact, tick);
			}
		}

		internal bool TryGet(OpenRA.Player enemy, int tick, out BotArmyBusyFact fact) =>
			ArmyBusyRule.Read(states.GetValueOrDefault(enemy), tick, maxAge, out fact);

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void Note(OpenRA.Player enemy, BotArmyBusyFact? previous, BotArmyBusyFact? next, int tick)
		{
#if CAMEO_DEV_LOGGING
			if (previous == null && next == null)
				return;

			var hub = self.World.WorldActor.TraitOrDefault<CameoLogHub>();
			if (hub == null || !hub.Decisions.Enabled)
				return;

			void Emit(string reason, BotArmyBusyFact f)
			{
				hub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, "master_ai")
					.Int("seat", Array.IndexOf(self.World.Players, self)).Str("decision", "army_busy").Str("reason", reason)
					.Int("enemy", Array.IndexOf(self.World.Players, enemy)).Int("x", f.Location.X).Int("y", f.Location.Y)
					.Int("value", f.Value).Int("share", f.SharePermille).Int("since", f.SinceTick).Int("age", tick - f.SeenTick)
					.Bool("contact", f.Contact));
			}

			if (previous.HasValue && (!next.HasValue || previous.Value.SinceTick != next.Value.SinceTick))
				Emit("end", previous.Value);
			if (!next.HasValue)
				return;

			if (!previous.HasValue || previous.Value.SinceTick != next.Value.SinceTick)
				Emit("start", next.Value);
			else if (previous.Value.Location != next.Value.Location || previous.Value.Contact != next.Value.Contact)
				Emit("move", next.Value);
#endif
		}
	}
}
