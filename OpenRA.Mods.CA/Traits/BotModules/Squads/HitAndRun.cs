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

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	public static class HitAndRun
	{
		public enum Action { Stay, FinishVolley, Leave, Wait, Return, Home }
		public readonly record struct Enemy(int Value, int Speed, int Range, int Distance);
		public readonly record struct Reading(int Value, int Age);
		public readonly record struct Rules(int Fight, int Return, int Lead, int Horizon, int Wait, int Repair, int Age, int Strikes);
		public readonly record struct Group(long Value, int Speed, int Health, int Count, bool Loss, int Strikes, int Waited, bool VolleyUsed);

		public static bool FailedStrike(long initial, long left, int initialCredit, int credit) =>
			left < initial && credit <= initialCredit;

		public static Action Decide(Group group, IReadOnlyList<Enemy> enemies, Reading here, Reading target, int targetHp, int volley, Rules rules) =>
			Decide(group, enemies, here, target, targetHp, volley, rules, out _, out _, out _, out _);

		public static Action Decide(Group group, IReadOnlyList<Enemy> enemies, Reading here, Reading target, int targetHp, int volley, Rules rules,
			out long incoming, out int contact, out int fastest, out int lead)
		{
			incoming = 0;
			contact = int.MaxValue;
			fastest = 0;
			for (var i = 0; i < enemies.Count; i++)
			{
				var enemy = enemies[i];
				var gap = Math.Max(0, enemy.Distance - enemy.Range);
				if (gap > 0 && enemy.Speed <= 0)
					continue;

				var ticks = gap == 0 ? 0 : (int)(((long)gap + enemy.Speed - 1) / enemy.Speed);
				if (ticks > rules.Horizon)
					continue;

				contact = Math.Min(contact, ticks);
				fastest = Math.Max(fastest, enemy.Speed);
				incoming += enemy.Value;
			}

			lead = (int)Math.Min(int.MaxValue, (long)rules.Lead * fastest / Math.Max(1, group.Speed));
			if (group.Loss || group.Count < 3 || group.Value <= 0)
				return Action.Home;

			var nearby = here.Age >= 0 && here.Age <= rules.Age;
			var bar = group.Value * rules.Fight;
			var leave = (nearby && 100L * here.Value > bar) || (incoming * 100 > bar && contact <= lead);
			if (group.Waited >= 0)
			{
				if (group.Strikes >= rules.Strikes)
					return Action.Home;

				if (leave)
					return Action.Leave;

				var limit = group.Value * Math.Min(rules.Return, rules.Fight - 1);
				return group.Waited >= rules.Wait && nearby && 100L * target.Value <= limit &&
					100L * Math.Max(incoming, here.Value) <= limit ? Action.Return : Action.Wait;
			}

			if (group.VolleyUsed)
				return Action.Leave;

			if (!leave)
				return Action.Stay;

			return targetHp > 0 && volley >= targetHp ? Action.FinishVolley : Action.Leave;
		}
	}
}
