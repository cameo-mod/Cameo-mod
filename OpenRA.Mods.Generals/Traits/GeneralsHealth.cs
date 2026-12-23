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
	/// The engine's Health hardcodes 75, 50 and 25 percent and its DamageState is not virtual, so this class re-implements the damage path of IHealth on top of
	/// Health (the engine's other code still finds a Health). Mapping: damaged art and sounds (engine Heavy) at or below DamagedPercent, critical (engine
	/// Critical) at or below ReallyDamagedPercent. Medium is never used.
	/// </summary>
	public class GeneralsHealthInfo : HealthInfo
	{
		[Desc("Retail UnitDamagedThreshold in percent: at or below this the actor is in the damaged state (engine Heavy, the `damaged-` sequences).")]
		public readonly int DamagedPercent = 70;

		[Desc("Retail UnitReallyDamagedThreshold in percent: at or below this the actor is in the really damaged state (engine Critical, the `critical-` sequences).")]
		public readonly int ReallyDamagedPercent = 35;

		public override object Create(ActorInitializer init) { return new GeneralsHealth(init, this); }
	}

	public class GeneralsHealth : Health, IHealth
	{
		readonly GeneralsHealthInfo info;

		public GeneralsHealth(ActorInitializer init, GeneralsHealthInfo info)
			: base(init, info)
		{
			this.info = info;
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

		// The engine's Health keeps its notification lists private and its HP setter private. The accessors below read and write the base's own
		// members, so the base still builds the lists in Created and follows owner changes; only the damage path here is replaced.
		[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_HP")]
		static extern void SetHP(Health h, int value);

		[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "notifyDamageStateChanged")]
		static extern ref INotifyDamageStateChanged[] NotifyDamageStateChanged(Health h);

		[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "notifyDamage")]
		static extern ref INotifyDamage[] NotifyDamage(Health h);

		[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "notifyDamagePlayer")]
		static extern ref INotifyDamage[] NotifyDamagePlayer(Health h);

		[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "damageModifiers")]
		static extern ref IDamageModifier[] DamageModifiers(Health h);

		[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "damageModifiersPlayer")]
		static extern ref IDamageModifier[] DamageModifiersPlayer(Health h);

		[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "notifyKilled")]
		static extern ref INotifyKilled[] NotifyKilled(Health h);

		[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "notifyKilledPlayer")]
		static extern ref INotifyKilled[] NotifyKilledPlayer(Health h);

		[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "physicalStateShields")]
		static extern ref IPhysicalStateShield[] PhysicalStateShields(Health h);

		public new void Resurrect(Actor self, Actor repairer)
		{
			if (!IsDead)
				return;

			SetHP(this, MaxHP);

			var ai = new AttackInfo
			{
				Attacker = repairer,
				Damage = new Damage(-MaxHP),
				DamageState = DamageState,
				PreviousDamageState = DamageState.Dead,
			};

			foreach (var nd in NotifyDamage(this))
				nd.Damaged(self, ai);
			foreach (var nd in NotifyDamagePlayer(this))
				nd.Damaged(self, ai);

			foreach (var nd in NotifyDamageStateChanged(this))
				nd.DamageStateChanged(self, ai);

			if (info.NotifyAppliedDamage && repairer != null && repairer.IsInWorld && !repairer.IsDead)
			{
				foreach (var nd in repairer.TraitsImplementing<INotifyAppliedDamage>())
					nd.AppliedDamage(repairer, self, ai);
				foreach (var nd in repairer.Owner.PlayerActor.TraitsImplementing<INotifyAppliedDamage>())
					nd.AppliedDamage(repairer, self, ai);
			}
		}

		/// <summary>Set by ScriptedHealthLog (test maps only): every damage taken is written to debug.log with the incoming value, each modifier that is not 100 and the value after shields.</summary>
		public static bool DebugDamage;

		public new void InflictDamage(Actor self, Actor attacker, Damage damage, bool ignoreModifiers)
		{
			// Overkill! Don't count extra hits as more kills!
			if (IsDead)
				return;

			var oldState = DamageState;
			var projectileType = damage.ProjectileType;
			var dbgIn = damage.Value;
			var dbgMods = DebugDamage ? new System.Text.StringBuilder() : null;

			// Apply any damage modifiers (the engine's own inlined loop)
			if (!ignoreModifiers && damage.Value > 0)
			{
				var appliedDamage = (decimal)damage.Value;
				foreach (var dm in DamageModifiers(this))
				{
					var modifier = dm.GetDamageModifier(attacker, damage);
					if (modifier != 100)
					{
						appliedDamage *= modifier / 100m;
						dbgMods?.Append(" " + dm.GetType().Name + "=" + modifier);
					}
				}

				foreach (var dm in DamageModifiersPlayer(this))
				{
					var modifier = dm.GetDamageModifier(attacker, damage);
					if (modifier != 100)
					{
						appliedDamage *= modifier / 100m;
						dbgMods?.Append(" player:" + dm.GetType().Name + "=" + modifier);
					}
				}

				damage = new Damage((int)appliedDamage, damage.DamageTypes, projectileType);
			}

			var shields = PhysicalStateShields(this);
			if (damage.Value > 0 && shields != null && shields.Length > 0)
			{
				foreach (var shield in shields)
				{
					damage = shield.AbsorbDamage(self, attacker, damage);
					if (damage.Value <= 0)
					{
						damage = new Damage(0, damage.DamageTypes, damage.ProjectileType);
						break;
					}
				}
			}

			if (DebugDamage && dbgIn > 0)
				Log.Write("debug", "DamageDebug: tick " + self.World.WorldTick + " " + self.Info.Name + " from " + (attacker != null ? attacker.Info.Name : "none") + " warhead damage " + dbgIn
					+ " modifiers:" + (dbgMods.Length == 0 ? " none" : dbgMods.ToString()) + " after shields " + damage.Value + " types " + string.Join(",", damage.DamageTypes));

			SetHP(this, (HP - damage.Value).Clamp(0, MaxHP));

			var ai = new AttackInfo
			{
				Attacker = attacker,
				Damage = damage,
				ProjectileType = damage.ProjectileType,
				DamageState = DamageState,
				PreviousDamageState = oldState,
			};

			foreach (var nd in NotifyDamage(this))
				nd.Damaged(self, ai);
			foreach (var nd in NotifyDamagePlayer(this))
				nd.Damaged(self, ai);

			if (DamageState != oldState)
				foreach (var nd in NotifyDamageStateChanged(this))
					nd.DamageStateChanged(self, ai);

			if (info.NotifyAppliedDamage && attacker != null && attacker.IsInWorld && !attacker.IsDead)
			{
				foreach (var nd in attacker.TraitsImplementing<INotifyAppliedDamage>())
					nd.AppliedDamage(attacker, self, ai);
				foreach (var nd in attacker.Owner.PlayerActor.TraitsImplementing<INotifyAppliedDamage>())
					nd.AppliedDamage(attacker, self, ai);
			}

			if (HP == 0)
			{
				foreach (var nd in NotifyKilled(this))
					nd.Killed(self, ai);
				foreach (var nd in NotifyKilledPlayer(this))
					nd.Killed(self, ai);

				if (RemoveOnDeath)
					self.Dispose();
			}
		}

		public new void Kill(Actor self, Actor attacker, BitSet<DamageType> damageTypes)
		{
			InflictDamage(self, attacker, new Damage(MaxHP, damageTypes), true);
		}
	}
}
