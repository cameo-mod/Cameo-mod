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
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	/// <summary>
	/// Health whose damage states follow retail Generals. Retail ActiveBody.cpp calcDamageState: ratio above UnitDamagedThreshold is PRISTINE, above
	/// UnitReallyDamagedThreshold is DAMAGED, above zero is REALLYDAMAGED; Data\INI\GameData.ini sets 0.7 and 0.35 (Generals INI.big and Zero Hour INIZH.big).
	/// The engine's Health hardcodes 75, 50 and 25 percent and its DamageState is not virtual. Its damage path is not copied: every hit, kill and
	/// resurrection runs in the engine's own Health, so whatever the engine does there happens here too. Only the damage state that listeners are told
	/// is replaced. Mapping: damaged art and sounds (engine Heavy) at or below DamagedPercent, critical (engine Critical) at or below
	/// ReallyDamagedPercent. Medium is never used.
	/// </summary>
	public class GeneralsHealthInfo : HealthInfo
	{
		[Desc("Retail UnitDamagedThreshold in percent: at or below this the actor is in the damaged state (engine Heavy, the `damaged-` sequences).")]
		public readonly int DamagedPercent = 70;

		[Desc("Retail UnitReallyDamagedThreshold in percent: at or below this the actor is in the really damaged state (engine Critical, the `critical-` sequences).")]
		public readonly int ReallyDamagedPercent = 35;

		public override object Create(ActorInitializer init) { return new GeneralsHealth(init, this); }
	}

	public class GeneralsHealth : Health, IHealth, INotifyAddedToWorld
	{
		readonly GeneralsHealthInfo info;

		// What Health sees in place of its listener lists. The two relays forward to the real listeners; the state list stays empty.
		readonly INotifyDamage[] actorRelay;
		readonly INotifyDamage[] playerRelay;
		readonly INotifyDamageStateChanged[] noStateListeners = new INotifyDamageStateChanged[0];

		INotifyDamage[] actorListeners;
		INotifyDamage[] playerListeners;
		INotifyDamageStateChanged[] stateListeners;

		// The state the listeners were last told.
		DamageState reported;

		public GeneralsHealth(ActorInitializer init, GeneralsHealthInfo info)
			: base(init, info)
		{
			this.info = info;
			actorRelay = new INotifyDamage[] { new Relay(ActorDamaged) };
			playerRelay = new INotifyDamage[] { new Relay(PlayerDamaged) };
		}

		/// <summary>The retail damage state of hp out of maxHp. Retail PRISTINE (above the damaged threshold) is Light here, and Undamaged only at full health,
		/// as the engine does, so the sprites keep their undamaged look above the threshold.</summary>
		public static DamageState StateFor(int hp, int maxHp, int damagedPercent, int reallyDamagedPercent)
		{
			if (hp == maxHp)
				return DamageState.Undamaged;

			if (hp <= 0)
				return DamageState.Dead;

			if (hp * 100L > maxHp * (long)damagedPercent)
				return DamageState.Light;

			if (hp * 100L > maxHp * (long)reallyDamagedPercent)
				return DamageState.Heavy;

			return DamageState.Critical;
		}

		public new DamageState DamageState => StateFor(HP, MaxHP, info.DamagedPercent, info.ReallyDamagedPercent);

		DamageState IHealth.DamageState => DamageState;

		// Health keeps its listener lists private. It fills them in Created and fills the player list again when the owner changes.
		[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "notifyDamageStateChanged")]
		static extern ref INotifyDamageStateChanged[] NotifyDamageStateChanged(Health h);

		[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "notifyDamage")]
		static extern ref INotifyDamage[] NotifyDamage(Health h);

		[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "notifyDamagePlayer")]
		static extern ref INotifyDamage[] NotifyDamagePlayer(Health h);

		/// <summary>Puts the relays in place of Health's lists. Compared by reference every time, because Health makes a new player list on an owner change.</summary>
		void Wrap()
		{
			ref var states = ref NotifyDamageStateChanged(this);
			if (states != noStateListeners)
			{
				if (stateListeners == null)
					reported = DamageState;

				stateListeners = states;
				states = noStateListeners;
			}

			ref var actor = ref NotifyDamage(this);
			if (actor != actorRelay)
			{
				actorListeners = actor;
				actor = actorRelay;
			}

			ref var player = ref NotifyDamagePlayer(this);
			if (player != playerRelay)
			{
				playerListeners = player;
				player = playerRelay;
			}
		}

		// Also wraps an actor whose first hit comes from code that calls Health itself.
		void INotifyAddedToWorld.AddedToWorld(Actor self)
		{
			Wrap();
		}

		// Health has changed HP and built the notice with its own thresholds: the retail states go in before anyone reads it.
		void ActorDamaged(Actor self, AttackInfo e)
		{
			e.PreviousDamageState = reported;
			e.DamageState = reported = DamageState;

			foreach (var nd in actorListeners)
				nd.Damaged(self, e);

			// a listener may have changed the owner; Health reads the player list after this returns
			Wrap();
		}

		void PlayerDamaged(Actor self, AttackInfo e)
		{
			foreach (var nd in playerListeners)
				nd.Damaged(self, e);

			// Health's own test would use its thresholds, so the change of state is announced here, at the same place in the order of calls.
			// A previous state of Dead is a resurrection, which is always announced.
			if (e.PreviousDamageState == DamageState.Dead || DamageState != e.PreviousDamageState)
				foreach (var nd in stateListeners)
					nd.DamageStateChanged(self, e);
		}

		public new void Resurrect(Actor self, Actor repairer)
		{
			Wrap();
			base.Resurrect(self, repairer);
		}

		/// <summary>Set by ScriptedHealthLog (test maps only): every damage taken is written to debug.log with the incoming value and the hit points before and after.</summary>
		public static bool DebugDamage;

		public new void InflictDamage(Actor self, Actor attacker, Damage damage, bool ignoreModifiers)
		{
			Wrap();
			var before = HP;
			base.InflictDamage(self, attacker, damage, ignoreModifiers);
			if (DebugDamage)
				LogDamage(self, attacker, damage.Value, before, damage.DamageTypes);
		}

		public new void Kill(Actor self, Actor attacker, BitSet<DamageType> damageTypes)
		{
			Wrap();
			var before = HP;
			base.Kill(self, attacker, damageTypes);
			if (DebugDamage)
				LogDamage(self, attacker, MaxHP, before, damageTypes);
		}

		void LogDamage(Actor self, Actor attacker, int value, int before, BitSet<DamageType> damageTypes)
		{
			if (value > 0 && before > 0)
				Log.Write("debug", "DamageDebug: tick " + self.World.WorldTick + " " + self.Info.Name + " from " + (attacker != null ? attacker.Info.Name : "none")
					+ " warhead damage " + value + " hp " + before + " -> " + HP + " types " + string.Join(",", damageTypes));
		}

		sealed class Relay : INotifyDamage
		{
			readonly Action<Actor, AttackInfo> forward;

			public Relay(Action<Actor, AttackInfo> forward)
			{
				this.forward = forward;
			}

			void INotifyDamage.Damaged(Actor self, AttackInfo e)
			{
				forward(self, e);
			}
		}
	}
}
