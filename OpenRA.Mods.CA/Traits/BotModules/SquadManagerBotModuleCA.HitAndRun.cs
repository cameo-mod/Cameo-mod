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
using System.Linq;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		public const string HitRun = "hit_and_run_01";
	}

	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("Escape, repair and strike again with one claimed raid group.")]
		public readonly bool HitRunEnabled = false;
	}

	public partial class SquadManagerBotModuleCA
	{
		AblationLatch ablateHitRun;
		bool HitRunOn => Info.HitRunEnabled && !ablateHitRun.Off(Player, AblationIds.HitRun);

		internal readonly record struct HitSample(HitAndRun.Action Answer, HitAndRun.Group Group, HitAndRun.Reading Here,
			HitAndRun.Reading Target, int Hp, int Volley, long Incoming, int Contact, int Fastest, int Lead, CPos? Centre);

		internal HitAndRun.Rules HitRules()
		{
			if (!pressureKnobsSearched)
			{
				pressureKnobs = Player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				pressureKnobsSearched = true;
			}

			int ReadHar(string key, int prior, int min, int max) => RefineryLearn.Resolve(pressureKnobs, key, prior, min, max);
			var fight = ReadHar("har.fight_ratio_pct", 60, 20, 150);
			return new HitAndRun.Rules(fight, Math.Min(fight - 1, ReadHar("har.return_ratio_pct", 40, 10, 100)),
				ReadHar("har.lead_ticks", 75, 25, 300), ReadHar("har.contact_horizon_ticks", 300, 100, 900),
				ReadHar("har.wait_ticks", 500, 150, 3000), ReadHar("har.repair_health_pct", 40, 10, 80),
				ReadHar("har.map_age_ticks", 250, 50, 1500), ReadHar("har.max_strikes", 4, 1, 10));
		}

		readonly List<HitAndRun.Enemy> hitEnemies = new();
		readonly Dictionary<CPos, int> hitSight = new();

		HitAndRun.Reading HitReading(CPos cell, CPos objective)
		{
			// A zero on the merged map does not prove a clear observation. Age our own sight stamps only.
			var now = World.WorldTick;
			var value = TankSneakExposure(cell);
			if (threatProviders != null && Player.Shroud.IsVisible(cell))
			{
				if (hitSight.Count >= 128 && !hitSight.ContainsKey(cell))
				{
					var keep = hitSight.TryGetValue(objective, out var stamp);
					hitSight.Clear();
					if (keep)
						hitSight[objective] = stamp;
				}

				hitSight[cell] = now;
				return new HitAndRun.Reading(value, 0);
			}

			return hitSight.TryGetValue(cell, out var saved)
				? new HitAndRun.Reading(value, now - saved)
				: new HitAndRun.Reading(value, -1);
		}

		internal HitSample ObserveHit(IReadOnlyList<Actor> members, Actor leader, CPos objective, Actor visibleTarget,
			bool loss, int strikes, int waited, bool volleyUsed, HitAndRun.Rules rules)
		{
			long value = 0;
			var speed = int.MaxValue;
			var health = 100;
			long volley = 0;
			var count = 0;
			var hp = -1;
			BotUnitProfile profile = null;
			if (visibleTarget != null && !visibleTarget.Disposed && visibleTarget.IsInWorld && !visibleTarget.IsDead && visibleTarget.CanBeViewedByPlayer(Player) &&
				!DisguiseFools(visibleTarget, Player.PlayerActor) &&
				Player.RelationshipWith(visibleTarget.Owner) == PlayerRelationship.Enemy)
			{
				hp = visibleTarget.TraitOrDefault<IHealth>()?.HP ?? -1;
				profile = BotUnitProfiles.Get(World.Map.Rules, visibleTarget.Info);
			}

			for (var i = 0; i < members.Count; i++)
			{
				var a = members[i];
				if (a == null || a.IsDead || !a.IsInWorld || a.Owner != Player)
					continue;

				count++;
				value += UnitValue(a);
				speed = Math.Min(speed, a.Info.TraitInfoOrDefault<MobileInfo>()?.Speed ?? 0);
				health = Math.Min(health, RepairHealthPerMille(a) / 10);
				if (profile == null)
					continue;

				var distance = (visibleTarget.CenterPosition - a.CenterPosition).HorizontalLength;
				foreach (var w in BotUnitProfiles.Get(World.Map.Rules, a.Info).Weapons)
					if (w.Range.Length >= distance && w.CanTarget(profile.TargetTypes) && w.MainDamage > 0)
						volley += (long)w.MainDamage * Math.Max(1, w.Burst) *
							(profile.Armor != null && w.Versus.TryGetValue(profile.Armor, out var pct) ? pct : 100) / 100;
			}

			hitEnemies.Clear();
			long x = 0;
			long y = 0;
			var obs = ArmedTeamObservation(Info.UseTeamVisibleEnemyScan, false);
			IEnumerable<Actor> seen = obs != null ? obs.VisibleEnemies : World.FindActorsInCircle(leader.CenterPosition, WDist.FromCells(32));
			foreach (var a in seen)
			{
				if (a == null || !a.IsInWorld || a.IsDead || !(obs != null ? obs.IsVisibleTo(a, Player) : a.CanBeViewedByPlayer(Player)) ||
					Player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy || !a.Info.HasTraitInfo<AttackBaseInfo>())
					continue;

				if (DisguiseFools(a, Player.PlayerActor))
					continue;

				var enemy = BotUnitProfiles.Get(World.Map.Rules, a.Info);
				var distance = (leader.CenterPosition - a.CenterPosition).HorizontalLength;
				var range = enemy.MaxRange.Length;
				if (distance - range > (long)enemy.Speed * rules.Horizon)
					continue;

				hitEnemies.Add(new HitAndRun.Enemy(UnitValue(a), enemy.Speed, range, distance));
				x += a.Location.X;
				y += a.Location.Y;
			}

			var group = new HitAndRun.Group(value, speed, health, count, loss, strikes, waited, volleyUsed);
			var here = HitReading(leader.Location, objective);
			var there = HitReading(objective, objective);
			var damage = (int)Math.Clamp(volley, 0L, (long)int.MaxValue);
			var answer = HitAndRun.Decide(group, hitEnemies, here, there, hp, damage, rules, out var incoming, out var contact, out var fastest, out var lead);
			return new HitSample(answer, group, here, there, hp, damage, incoming, contact, fastest, lead,
				hitEnemies.Count == 0 ? null : new CPos((int)(x / hitEnemies.Count), (int)(y / hitEnemies.Count)));
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		internal void HitRow(string play, HitSample sample, CPos anchor, int anchorValue)
		{
#if CAMEO_DEV_LOGGING
			var line = PressureLine("hit_run", sample.Answer.ToString(), play, true);
			if (line != null)
				CommitPressure(line.Str("play", play).Int("strike", sample.Group.Strikes).Long("own", sample.Group.Value)
					.Long("incoming", sample.Incoming).Int("contact", sample.Contact).Int("speed", sample.Group.Speed)
					.Int("fastest", sample.Fastest).Int("lead", sample.Lead).Int("here", sample.Here.Value)
					.Int("here_age", sample.Here.Age).Int("target", sample.Target.Value).Int("target_age", sample.Target.Age)
					.Int("hp", sample.Hp).Int("volley", sample.Volley).Int("x", anchor.X).Int("y", anchor.Y).Int("anchor_value", anchorValue));
#endif
		}

		sealed partial class TankSneakPlay
		{
			bool hitRun;
			int strikes;
			int waitTick;
			int escapeTick;
			int anchorMoves;
			int strikeCredit;
			long strikeValue;
			bool failedStrike;
			bool usedVolley;
			bool strikeOpen;
			CPos anchor;
			HitAndRun.Action? previous;

			void StartStrike()
			{
				strikes++;
				strikeOpen = true;
				strikeCredit = payoff.EnemyEconDamage;
				strikeValue = PresentValue();
				failedStrike = false;
				usedVolley = false;
				anchorMoves = 0;
				waitTick = escapeTick = -1;
				sharedWaitStart = -1;
				previous = null;
			}

			void CloseStrike()
			{
				if (!strikeOpen)
					return;

				strikeOpen = false;
				failedStrike = HitAndRun.FailedStrike(strikeValue, PresentValue(), strikeCredit, payoff.EnemyEconDamage);
#if CAMEO_DEV_LOGGING
				var row = m.PressureLine("hit_run_strike", "end", Id, true);
				if (row != null)
					m.CommitPressure(row.Int("strike", strikes).Int("econ", payoff.EnemyEconDamage - strikeCredit)
						.Long("lost", Math.Max(0, strikeValue - PresentValue())).Int("left", ids.Count));
#endif
			}

			// A living member that left the squad since the last visit (repair pass) is not a loss.
			void ForgetHandedOver()
			{
				var held = Held();
				foreach (var id in ids)
				{
					var a = m.World.GetActorById(id);
					if (a == null || a.IsDead || !a.IsInWorld || a.Owner != m.Player || held.Contains(a))
						continue;

					var value = m.UnitValue(a);
					startValue = TankSneak.StrengthAfterRelease(startValue, value);
					strikeValue = TankSneak.StrengthAfterRelease(strikeValue, value);
				}
			}

			void RepairAtAnchor(HitAndRun.Rules rules)
			{
				if (!m.pressureSquads.TryGetValue(Id, out var squad) || !RepairDispatch.IsRegistered(m.Player))
					return;

				var slots = Math.Min(RepairDispatch.MaxSquadSendsPerPass, RepairDispatch.ShareLeft(squad, m.Player));
				foreach (var a in Held())
				{
					if (slots <= 0 || ids.Count <= 3)
						break;

					if (RepairHealthPerMille(a) >= rules.Repair * 10 || (a.Location - anchor).LengthSquared > 49 ||
						!m.DutyMayTake(DutyTakeSite.Repair, ArmyDuty.Idle, false, DutyHold.NoSeq, a, nameof(RepairAtAnchor)))
						continue;

					if (RepairDispatch.TryDispatch(squad, a))
					{
						startValue = TankSneak.StrengthAfterRelease(startValue, m.UnitValue(a));
						ids.Remove(a.ActorID);
						slots--;
					}
				}
			}

			bool HitGuard(int now, IPressureContext ctx, Actor leader)
			{
				var rules = m.HitRules();
				if (SharedRoutes && sharedWaitStart >= 0 && now - sharedWaitStart >= 2 * rules.Wait)
				{
					Return(now, ctx, leader, "wait_deadline");
					return true;
				}

				var loss = TankSneak.AbortDue(PresentValue(), startValue,
					Knob(TankSneakAbortRatioKnob, m.Info.TankSneakAbortRatioPct, 10, 80), 0, 100);
				if (escapeTick >= 0 && waitTick < 0 && !loss && ids.Count >= 3)
				{
					if ((leader.Location - anchor).LengthSquared <= 49)
					{
						waitTick = now;
						if (SharedRoutes && sharedWaitStart < 0)
							sharedWaitStart = now;
					}
					else if (now - escapeTick <= m.Info.TankSneakLegTimeoutTicks)
					{
						if (SharedRoutes)
							FollowSharedEscape(now, ctx, leader);
						return true;
					}
					else
					{
						Return(now, ctx, leader, "escape_timeout");
						return true;
					}
				}

				if (waitTick >= 0)
					CloseStrike();

				var elapsed = waitTick < 0 ? -1 : now - (SharedRoutes ? sharedWaitStart : waitTick);
				var ceiling = SharedRoutes ? Math.Min(bar, PresentValue() * rules.Return / 100) : 0;
				var nextSite = SharedRoutes && elapsed >= rules.Wait && sharedTried.Count < SharedRaidCandidates
					? PickSharedSite(ctx, leader.Location, ceiling, payoff.EnemyEconDamage > strikeCredit) : null;
				var hasSite = elapsed < rules.Wait || (SharedRoutes ? nextSite.HasValue : WeakSite(ctx, leader.Location, rules));
				var visible = elapsed < 0 && stage == TankSneak.Stage.Hunt && m.RaidSharedTargetResolve(targetId, out var seen) == RaidSharedTargetStatus.Visible ? seen : null;
				var sample = m.ObserveHit(Held(), leader, nextSite?.Location ?? destination, visible, loss || failedStrike, strikes, elapsed, usedVolley, rules);
				var answer = !hasSite && sample.Answer == HitAndRun.Action.Return ? HitAndRun.Action.Wait : sample.Answer;
				if (answer == HitAndRun.Action.Leave && (anchorMoves >= 3 || !QuietAnchor(leader, sample.Centre ?? destination, out anchor)))
					answer = HitAndRun.Action.Home;
				if ((answer == HitAndRun.Action.Wait && elapsed >= 2 * rules.Wait) ||
					(SharedRoutes && elapsed >= 0 && sharedTried.Count >= SharedRaidCandidates && answer != HitAndRun.Action.Leave))
					answer = HitAndRun.Action.Home;

				if (answer != previous)
				{
					previous = answer;
					m.HitRow(Id, sample with { Answer = answer }, anchor, m.World.Map.Contains(anchor) ? m.TankSneakExposure(anchor) : -1);
				}

				switch (answer)
				{
					case HitAndRun.Action.Stay:
						return false;
					case HitAndRun.Action.FinishVolley:
						usedVolley = true;
						return true;
					case HitAndRun.Action.Leave:
						if (SharedRoutes)
						{
							StartCheckedSharedEscape(now, ctx);
							return true;
						}

						waitTick = -1;
						escapeTick = now;
						anchorMoves++;
						ctx.Move(Id, ids, anchor, false);
						return true;
					case HitAndRun.Action.Wait:
						if (sample.Incoming == 0 && sample.Here.Age == 0 && sample.Here.Value <= bar)
							RepairAtAnchor(rules);
						return true;
					case HitAndRun.Action.Return:
						if (SharedRoutes)
						{
							if (nextSite is { } choice)
								TrySharedStrike(now, ctx, leader, choice, ceiling, false);
							return true;
						}

						StartStrike();
						BeginArc(now, ctx, leader);
						travelDeadline = now + 2L * Math.Max(1, m.Info.TankSneakLegTimeoutTicks) * (route.Count + 2L) + m.Info.TankSneakHuntTicks;
						return true;
					default:
						aborted = failedStrike || loss || ids.Count < 3;
						Return(now, ctx, leader, "hit_home");
						return true;
				}
			}
		}
	}
}
