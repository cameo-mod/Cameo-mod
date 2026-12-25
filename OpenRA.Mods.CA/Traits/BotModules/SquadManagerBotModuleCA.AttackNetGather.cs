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
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class SquadManagerBotModuleCAInfo
	{
		[Desc("ATTACK-NET-PUBLISH-01 part B2 (a budget, not a learned value): the longest time in ticks a core draft waits at the nearest own defence " +
			"before it goes in. The wait also ends when the guard stands together or the building would fall first.")]
		public readonly int AttackNetGatherMaxTicks = 250;
	}

	// ATTACK-NET-PUBLISH-01 part B2 (USER 12-23; Orchestrator rulings 3 and 4; same switch and learned margin as part A). Owner: Fable.
	// The own-base answer of build 4 sent the pool to a hit building unit by unit (G1: 13 own-base claims, 28 guard deaths; G4: 10 and 16). Two rules:
	// a hit on a building that is not core is answered from the pool only when the defence there plus the pool beats the attackers seen (else the pool stays whole),
	// and a core draft, which keeps its full number, first gathers at the nearest own armed building and goes in together, unless the building would fall first.
	// A unit already in a fight is never pulled back to the post.
	// GUARD-FAR-ASSET-01 (Workhorse page ac8cad0b, Orchestrator ruling 12-23) is part of this patch: build 4 lost most of its army for far garrisoned village
	// houses (G4 8,540 lost for 780 killed, G5 17,830 for 10,000). A garrisoned civilian house never calls the pool, refineries and harvesters keep their
	// call like core buildings, and a guard whose asset is lost ends at once.
	public static class AttackNetGatherCA
	{
		/// <summary>A hit on a building that is not core, with attackers seen: held when the defence there plus the pool outside the scene does not beat them by the margin.</summary>
		public static bool OwnHeld(bool core, long attack, long defence, long poolValue, int marginPermille) =>
			!core && attack > 0 && !AttackNetCA.Beats(Math.Max(0, defence) + Math.Max(0, poolValue), attack, marginPermille);

		/// <summary>A new gather may start: none ran yet, or the last one started at least two budgets ago (a guard is not pulled back again and again).</summary>
		public static bool MayStart(int now, int lastStart, int maxTicks) => lastStart < 0 || (long)now - lastStart >= 2L * Math.Max(1, maxTicks);

		/// <summary>The gather is inside its budget.</summary>
		public static bool Open(int now, int start, int maxTicks) => start >= 0 && now - start < Math.Max(1, maxTicks);

		/// <summary>The ticks a unit needs for <paramref name="distance"/> at <paramref name="speed"/> (world units per tick); a unit without a speed is not waited for.</summary>
		public static long Eta(long distance, int speed) => speed > 0 ? Math.Max(0, distance) / speed : 0;

		/// <summary>
		/// The building would fall first: at the damage rate seen since the gather began (<paramref name="hpStart"/> down to <paramref name="hp"/> in
		/// <paramref name="elapsed"/> ticks) it lasts no longer than twice the time the farthest unit needs to reach the post (the second leg, post to building,
		/// and slow ground are in the factor). No damage seen yet = it does not.
		/// </summary>
		public static bool FallsFirst(long hpStart, long hp, int elapsed, long etaTicks)
		{
			if (hp <= 0)
				return true;

			var lost = hpStart - hp;
			if (lost <= 0 || elapsed <= 0)
				return false;

			return hp * elapsed <= 2 * Math.Max(0, etaTicks) * lost;
		}

		/// <summary>The tick of a unit's last health loss: now when it has less health than on the last pass, else what it was (-1 = none seen).</summary>
		public static int HitTick(int lastHp, int hp, int now, int lastHitTick) => lastHp > 0 && hp < lastHp ? now : lastHitTick;

		/// <summary>A recorded enemy hit is kept for the fighter window and then dropped (the table stays small).</summary>
		public static bool HitKept(int now, int hitTick, int windowTicks) => hitTick >= 0 && now - hitTick <= Math.Max(0, windowTicks);

		/// <summary>The newer of the hit seen by the health comparison and the hit the attack callback recorded (-1 = none).</summary>
		public static int LastHit(int sampled, int recorded) => Math.Max(sampled, recorded);

		/// <summary>A unit in a fight keeps fighting and is not pulled to the post: it aims at a target, or it lost health within the window.</summary>
		public static bool Fights(bool aiming, int now, int lastHitTick, int windowTicks) =>
			aiming || (lastHitTick >= 0 && now - lastHitTick <= Math.Max(0, windowTicks));

		/// <summary>A unit is waited for and ordered to the post: not in a fight, not there yet, and able to move (a unit without a speed never arrives).</summary>
		public static bool Walks(bool fights, bool atPost, int speed) => !fights && !atPost && speed > 0;

		/// <summary>GUARD-FAR-ASSET-01: an asset that keeps today's call (full draft, under the gather rule): a yard or producer (core), a refinery, a harvester.</summary>
		public static bool KeepsCall(bool core, bool refinery, bool harvester) => core || refinery || harvester;

		/// <summary>
		/// GUARD-FAR-ASSET-01: the guard's asset is lost (dead, gone, or no longer ours or an ally's), so the guard ends at once. Not while a core building is
		/// under attack: then the guard is needed at home anyway and the core rules decide.
		/// </summary>
		public static bool AssetLost(bool bound, bool stands, bool ours, bool coreEmergency) => bound && !coreEmergency && (!stands || !ours);

		/// <summary>Why the gather ends on this pass; null = it holds. <paramref name="gathered"/> = no unit is still on its way (fighters are not waited for).</summary>
		public static string Ends(bool open, bool victimStands, bool gathered, bool fallsFirst) =>
			!open ? "budget" : !victimStands ? "victim_gone" : gathered ? "gathered" : fallsFirst ? "falls_first" : null;
	}

	public partial class SquadManagerBotModuleCA
	{
		// One gather at a time: its start tick (kept after the end for the spacing of the next one), the post, the building and its health at the start.
		int attackNetGatherStart = -1;
		bool attackNetGatherOver = true;
		CPos attackNetGatherPost;
		SquadCA attackNetGatherGuard;
		Actor attackNetGatherVictim;
		IHealth attackNetGatherHealth;
		long attackNetGatherHp;

		// Per unit of the gathering guard: the health seen on the last pass and the tick of the last loss. The walkers of the current pass (reused list).
		readonly Dictionary<uint, (bool Known, int Hp, int HitTick)> attackNetGatherSeen = new();
		readonly List<Actor> attackNetGatherWalkers = new();

		// The tick of the last enemy hit on an own unit, from the attack callback, kept across the start of a gather; pruned past the fighter window.
		readonly Dictionary<uint, int> attackNetHitTicks = new();
		readonly List<uint> attackNetHitStale = new();

		/// <summary>GUARD-FAR-ASSET-01: a garrisoned civilian house (it changes owner with its garrison; own bunkers and defences do not) never calls the pool.</summary>
		bool AttackNetNoCall(Actor asset) => AttackNetOn && asset != null && IsGarrisonCivilian(asset.Info);

		/// <summary>GUARD-FAR-ASSET-01: yards, producers, refineries and harvesters keep their call.</summary>
		static bool AttackNetKeepsCall(Actor asset) =>
			AttackNetGatherCA.KeepsCall(ArbiterIsCore(asset), asset.Info.HasTraitInfo<RefineryInfo>(), asset.Info.HasTraitInfo<HarvesterInfo>());

		/// <summary>GUARD-FAR-ASSET-01: the scoped guard's asset is lost; the release check then releases at once and the far units walk home (ReleaseDefenders).</summary>
		bool AttackNetAssetLost(SquadCA guard)
		{
			var asset = releaseScopeVictim;
			if (!AttackNetOn || asset == null || !HasGuardReleaseScope(guard))
				return false;

			var stands = !asset.IsDead && asset.IsInWorld;
			var ours = asset.Owner == Player || (asset.Owner != null && Player.RelationshipWith(asset.Owner) == PlayerRelationship.Ally);
			return AttackNetGatherCA.AssetLost(true, stands, ours, CoreUnderAttackNow);
		}

		/// <summary>The need of the own-base answer after the net-fight test: 0 when a building that is not core is hit by more than the defence there and the pool can beat.</summary>
		long AttackNetOwnNeed(Actor victim, bool core, long attack, long defence, long poolValue, long need)
		{
			if (!AttackNetOn || need <= 0)
				return need;

			var margin = TeamLeadRaiderKnob(AttackNetCA.Knob, AttackNetCA.Prior, AttackNetCA.Min, AttackNetCA.Max);
			if (!AttackNetGatherCA.OwnHeld(core || CoreUnderAttackNow || (victim != null && AttackNetKeepsCall(victim)), attack, defence, poolValue, margin))
				return need;

			AttackNetRow("own", "held", -1, poolValue, defence, attack, -1, true, margin, World.WorldTick);
			return 0;
		}

		/// <summary>
		/// A core building was hit and units were drafted for it: the guard gathers at the own armed building nearest to the attack, when one stands within twice
		/// the attacker scan. No such building, a running gather, or one that started less than two budgets ago = nothing changes.
		/// </summary>
		void AttackNetGatherStart(bool core, Actor victim, WPos at, SquadCA guard, int drafted)
		{
			if (!AttackNetOn || drafted <= 0 || victim == null || !(core || AttackNetKeepsCall(victim)) || guard == null || guard.M13Response || ReferenceEquals(guard, m13ResponseSquad))
				return;

			var now = World.WorldTick;
			if (!AttackNetGatherCA.MayStart(now, attackNetGatherStart, Info.AttackNetGatherMaxTicks))
				return;

			var health = victim.TraitOrDefault<IHealth>();
			if (health == null)
				return;

			Actor post = null;
			var best = WDist.FromCells(2 * Info.DefendAllyAttackerScanCells).LengthSquared;
			foreach (var a in World.ActorsHavingTrait<AttackBase>())
			{
				if (a.Owner != Player || a.IsDead || !a.IsInWorld || !a.Info.HasTraitInfo<BuildingInfo>())
					continue;

				var d = (a.CenterPosition - at).HorizontalLengthSquared;
				if (d < best || (d == best && post != null && a.ActorID < post.ActorID))
				{
					best = d;
					post = a;
				}
			}

			if (post == null)
				return;

			attackNetGatherStart = now;
			attackNetGatherOver = false;
			attackNetGatherPost = post.Location;
			attackNetGatherGuard = guard;
			attackNetGatherVictim = victim;
			attackNetGatherHealth = health;
			attackNetGatherHp = health.HP;
			attackNetGatherSeen.Clear();
			AttackNetRow("gather", "start", guard.Units.Count, -1, -1, -1, -1, true, -1, now);
		}

		/// <summary>
		/// Called by the attack callback for every own actor: an enemy hit on a unit (not on a building or a harvester) is recorded, so a unit hit just before a
		/// gather starts, or hit and repaired between two passes, still counts as a fighter. The table is pruned when it grows past 64 entries.
		/// </summary>
		void AttackNetNoteHit(Actor self, AttackInfo e)
		{
			if (!AttackNetOn || self.Owner != Player || e.Damage is not { Value: > 0 } || !FireEnemyHit(e) || FirePriorityAsset(self))
				return;

			var now = World.WorldTick;
			attackNetHitTicks[self.ActorID] = now;
			if (attackNetHitTicks.Count <= 64)
				return;

			attackNetHitStale.Clear();
			foreach (var kv in attackNetHitTicks)
				if (!AttackNetGatherCA.HitKept(now, kv.Value, Math.Max(Info.ProtectInterval, IdleGuardRestTicks)))
					attackNetHitStale.Add(kv.Key);

			foreach (var id in attackNetHitStale)
				attackNetHitTicks.Remove(id);
		}

		/// <summary>The gather is over. The start tick stays: it spaces the next one.</summary>
		void AttackNetGatherEnd()
		{
			attackNetGatherOver = true;
			attackNetGatherGuard = null;
			attackNetGatherVictim = null;
			attackNetGatherHealth = null;
			attackNetGatherSeen.Clear();
			attackNetGatherWalkers.Clear();
		}

		/// <summary>Called by ReleaseDefenders: a released guard ends its gather, so the same squad object, filled again for another hit, is not held by the old one.</summary>
		void AttackNetGatherRelease(SquadCA guard)
		{
			if (guard != null && ReferenceEquals(guard, attackNetGatherGuard))
				AttackNetGatherEnd();
		}

		/// <summary>
		/// The protection state asks before it engages: true = <paramref name="walkers"/> attack-move to <paramref name="post"/> and wait there for the others.
		/// A unit in a fight (it aims at a target, or it lost health within ProtectInterval) is never a walker and is not waited for: it keeps fighting
		/// (Orchestrator 12-23: fighters are not pulled back under fire). A unit already at the post is no walker either.
		/// </summary>
		internal bool AttackNetGatherHolds(SquadCA guard, out CPos post, out List<Actor> walkers)
		{
			post = attackNetGatherPost;
			walkers = attackNetGatherWalkers;
			if (attackNetGatherOver || !AttackNetOn || !ReferenceEquals(guard, attackNetGatherGuard))
				return false;

			var now = World.WorldTick;
			var victim = attackNetGatherVictim;
			var stands = victim != null && !victim.IsDead && victim.IsInWorld;
			long eta = 0;
			var at = World.Map.CenterOfCell(post);
			var near = WDist.FromCells(Info.LureRallyRadiusCells).LengthSquared;
			walkers.Clear();
			foreach (var u in guard.Units)
			{
				var actor = u.Actor;
				if (actor.IsDead || !actor.IsInWorld)
					continue;

				var hp = actor.TraitOrDefault<IHealth>()?.HP ?? 0;
				attackNetGatherSeen.TryGetValue(actor.ActorID, out var seen);
				var hit = AttackNetGatherCA.LastHit(AttackNetGatherCA.HitTick(seen.Hp, hp, now, seen.Known ? seen.HitTick : -1),
					attackNetHitTicks.TryGetValue(actor.ActorID, out var recorded) ? recorded : -1);
				attackNetGatherSeen[actor.ActorID] = (true, hp, hit);

				var aiming = false;
				foreach (var attack in actor.TraitsImplementing<AttackBase>())
					aiming |= !attack.IsTraitDisabled && attack.IsAiming;

				var gap = actor.CenterPosition - at;
				var speed = actor.Info.TraitInfoOrDefault<MobileInfo>()?.Speed ?? 0;
				if (!AttackNetGatherCA.Walks(AttackNetGatherCA.Fights(aiming, now, hit, Info.ProtectInterval), gap.HorizontalLengthSquared <= near, speed))
					continue;

				walkers.Add(actor);
				eta = Math.Max(eta, AttackNetGatherCA.Eta(gap.HorizontalLength, speed));
			}

			var why = AttackNetGatherCA.Ends(AttackNetGatherCA.Open(now, attackNetGatherStart, Info.AttackNetGatherMaxTicks), stands, walkers.Count == 0,
				stands && AttackNetGatherCA.FallsFirst(attackNetGatherHp, attackNetGatherHealth.HP, now - attackNetGatherStart, eta));
			if (why == null)
				return true;

			AttackNetGatherEnd();
			AttackNetRow("gather", why, guard.Units.Count, -1, -1, -1, -1, true, -1, now);
			return false;
		}
	}
}
