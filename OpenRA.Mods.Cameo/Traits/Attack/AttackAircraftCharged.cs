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
using OpenRA.Activities;
using OpenRA.GameRules;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Effects;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[Desc("Aircraft attack that must hover over a locked target and charge before firing.",
		"Charge progress is deterministic and tick-based. It is bound to one target identity,",
		"continues while tracking within ChargeLockRange, and is reset by explicit Move/Land/",
		"ReturnToBase orders, Stop, disabling, target loss or target switching.",
		"The aircraft flies to target.CenterPosition instead of stopping at weapon range, and",
		"only charges/fires while within ChargeCenterRange of that center.")]
	public class AttackAircraftChargedInfo : AttackAircraftInfo
	{
		[Desc("Number of ticks of charging required before firing.")]
		public readonly int ChargeTicks = 200;

		[Desc("Minimum number of ticks after firing before charging can begin again.")]
		public readonly int PostFireDelay = 0;

		[Desc("Horizontal lock radius around the locked target within which charging continues.",
			"Allows small drift/tracking while the aircraft closes to firing range.")]
		public readonly WDist ChargeLockRange = new(1024);

		[Desc("Maximum horizontal distance from the locked target's CenterPosition within which",
			"the aircraft may charge and fire. The aircraft always flies to target.CenterPosition,",
			"so targets whose only TargetableOffsets lie far from their center still fire cleanly.")]
		public readonly WDist ChargeCenterRange = new(256);

		[Desc("One-shot charge-up sound played at the aircraft when charging starts. Leave empty to disable.")]
		public readonly string ChargeSound = null;

		[Desc("Volume modifier for the charge-up sound, relative to the game sound volume.")]
		public readonly float ChargeSoundVolume = 1f;

		[GrantedConditionReference]
		[Desc("Condition granted while the charge level is greater than zero.")]
		public readonly string ChargingCondition = null;

		[Desc("Image containing the charge-up glow sequence. Leave empty to disable the glow.")]
		public readonly string ChargeGlowImage = null;

		[SequenceReference(nameof(ChargeGlowImage), allowNullImage: true)]
		[Desc("Sequence played for the charge-up glow.")]
		public readonly string ChargeGlowSequence = "idle";

		[PaletteReference]
		[Desc("Palette used for the charge-up glow.")]
		public readonly string ChargeGlowPalette = "effect";

		[Desc("World offset from the actor center where the charge-up glow is drawn.")]
		public readonly WVec ChargeGlowOffset = WVec.Zero;

		[Desc("RGB tint multiplied into the charge-up glow.")]
		public readonly Color ChargeGlowTint = Color.White;

		[Desc("Glow alpha at the start of the charge, ramping to full when fully charged.")]
		public readonly float ChargeGlowMinAlpha = 0.25f;

		public override object Create(ActorInitializer init) { return new AttackAircraftCharged(init.Self, this); }

		public override void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			base.RulesetLoaded(rules, ai);

			if (ChargeTicks <= 0)
				throw new YamlException("AttackAircraftCharged ChargeTicks must be positive.");

			if (PostFireDelay < 0)
				throw new YamlException("AttackAircraftCharged PostFireDelay must not be negative.");

			if (ChargeGlowMinAlpha < 0f || ChargeGlowMinAlpha > 1f)
				throw new YamlException("AttackAircraftCharged ChargeGlowMinAlpha must be between 0 and 1.");

			if (ChargeSoundVolume < 0f)
				throw new YamlException("AttackAircraftCharged ChargeSoundVolume must not be negative.");

			if (ChargeCenterRange.Length <= 0)
				throw new YamlException("AttackAircraftCharged ChargeCenterRange must be positive.");
		}
	}

	public class AttackAircraftCharged : AttackAircraft, INotifyAttack, INotifyKilled, INotifyRemovedFromWorld
	{
		readonly AttackAircraftChargedInfo info;

		[VerifySync]
		int chargeLevel;

		[VerifySync]
		int postFireCooldown;

		// Client-local playback handle for the one-shot charge-up WAV; never synced.
		ISound chargeSound;

		int chargeSerial;
		int chargingToken = Actor.InvalidConditionToken;
		bool charging;
		Target lockedTarget;
		bool lockedTargetWasRequested;

		public int ChargeLevel => chargeLevel;
		public int ChargeSerial => chargeSerial;
		public bool IsCharging => charging && chargeLevel > 0;

		public AttackAircraftCharged(Actor self, AttackAircraftChargedInfo info)
			: base(self, info)
		{
			this.info = info;
		}

		protected override void Tick(Actor self)
		{
			if (postFireCooldown > 0)
				postFireCooldown--;

			UpdateCharge(self);
			base.Tick(self);
		}

		public override Activity GetAttackActivity(Actor self, AttackSource source, in Target newTarget,
			bool allowMove, bool forceAttack, Color? targetLineColor = null)
		{
			return new FlyOverAttack(self, source, newTarget, forceAttack, targetLineColor);
		}

		protected override bool CanAttack(Actor self, in Target target)
		{
			return chargeLevel >= info.ChargeTicks
				&& SameTarget(lockedTarget, target)
				&& IsOverTargetCenter(self, target)
				&& base.CanAttack(self, target);
		}

		protected override void FinishAttackTick(Actor self)
		{
			// AttackFollow's CanAimAtTarget range check uses the target's HitShape targetable
			// positions. A structure whose only targetable offset is farther from its center than
			// the weapon range cannot be aimed at even when the aircraft is directly overhead.
			// Allow the normal firing path once the lock/charge/overhead gates have passed.
			if (!IsAiming && chargeLevel >= info.ChargeTicks)
			{
				var target = Target.Invalid;
				if (RequestedTarget.IsValidFor(self) && SameTarget(lockedTarget, RequestedTarget))
					target = RequestedTarget;
				else if (OpportunityTarget.IsValidFor(self) && SameTarget(lockedTarget, OpportunityTarget))
					target = OpportunityTarget;

				if (target.Type != TargetType.Invalid && CanAttack(self, target))
				{
					IsAiming = true;
					DoAttack(self, target);
				}
			}

			base.FinishAttackTick(self);
		}

		public bool CanFireOverhead(Actor self, in Target target)
		{
			return chargeLevel >= info.ChargeTicks
				&& SameTarget(lockedTarget, target)
				&& IsOverTargetCenter(self, target);
		}

		bool IsOverTargetCenter(Actor self, in Target target)
		{
			if (target.Type == TargetType.Invalid)
				return false;

			var range = info.ChargeCenterRange.Length;
			return (target.CenterPosition - self.CenterPosition).HorizontalLengthSquared <= (long)range * range;
		}

		protected override void Created(Actor self)
		{
			base.Created(self);
			lockedTarget = Target.Invalid;
		}

		public override void OnStopOrder(Actor self)
		{
			ResetCharge(self);
			base.OnStopOrder(self);
		}

		void UpdateCharge(Actor self)
		{
			if (IsTraitDisabled || IsTraitPaused || self.IsDead || !self.IsInWorld)
			{
				ResetCharge(self);
				return;
			}

			// Explicit Move/Land/ReturnToBase orders replace the attack activity and cancel the charge.
			var activity = self.CurrentActivity;
			if (activity is Fly || activity is Land || activity is ReturnToBase)
			{
				ResetCharge(self);
				return;
			}

			// Post-fire delay blocks a new charge (and its sound/glow) while the catalyst
			// fuse resolves. ResetCharge never clears postFireCooldown and Tick decrements
			// it unconditionally, so cancels cannot bypass or freeze the delay.
			if (postFireCooldown > 0)
			{
				ResetCharge(self);
				return;
			}

			var target = Target.Invalid;
			var isRequested = false;
			if (RequestedTarget.IsValidFor(self))
			{
				target = RequestedTarget;
				isRequested = true;
			}
			else if (OpportunityTarget.IsValidFor(self))
				target = OpportunityTarget;

			if (!target.IsValidFor(self))
			{
				ResetCharge(self);
				return;
			}

			if (!SameTarget(lockedTarget, target))
			{
				ResetCharge(self);
				lockedTarget = target;
				lockedTargetWasRequested = isRequested;
			}
			else if (lockedTargetWasRequested && !isRequested)
			{
				// Ordered attack was cancelled; do not silently restart it as an opportunity target.
				ResetCharge(self);
				return;
			}

			var lockValid = HasAnyValidWeapons(target)
				&& target.IsInRange(self.CenterPosition, info.ChargeLockRange)
				&& IsOverTargetCenter(self, target)
				&& TargetInFiringArc(self, target, info.FacingTolerance);

			if (!lockValid)
			{
				ResetCharge(self);
				return;
			}

			if (!charging || chargeLevel == 0)
			{
				StopChargeSound();
				chargeSerial++;
				SpawnChargeGlow(self);
				if (!string.IsNullOrEmpty(info.ChargeSound) && info.ChargeSoundVolume > 0f)
				{
					// Play from ground level directly under the aircraft at an explicit volume,
					// matching the working Terran Battlecruiser yamatocharge.wav usage (Volume 5).
					var center = self.CenterPosition;
					var groundZ = center.Z - self.World.Map.DistanceAboveTerrain(center).Length;
					chargeSound = Game.Sound.Play(SoundType.World, info.ChargeSound, new WPos(center.X, center.Y, groundZ), info.ChargeSoundVolume);
				}
			}

			charging = true;
			if (chargeLevel < info.ChargeTicks)
				chargeLevel++;

			UpdateChargingCondition(self);
		}

		void ResetCharge(Actor self)
		{
			StopChargeSound();
			charging = false;
			chargeLevel = 0;
			lockedTarget = Target.Invalid;
			lockedTargetWasRequested = false;
			UpdateChargingCondition(self);
		}

		void StopChargeSound()
		{
			if (chargeSound == null)
				return;

			Game.Sound.StopSound(chargeSound);
			chargeSound = null;
		}

		void UpdateChargingCondition(Actor self)
		{
			if (string.IsNullOrEmpty(info.ChargingCondition))
				return;

			if (IsCharging && chargingToken == Actor.InvalidConditionToken)
				chargingToken = self.GrantCondition(info.ChargingCondition);
			else if (!IsCharging && chargingToken != Actor.InvalidConditionToken)
				chargingToken = self.RevokeCondition(chargingToken);
		}

		void SpawnChargeGlow(Actor self)
		{
			if (string.IsNullOrEmpty(info.ChargeGlowImage))
				return;

			var glow = new CatalystChargeGlow(self.World, self, this, info, chargeSerial);
			self.World.AddFrameEndTask(w => w.Add(glow));
		}

		static bool SameTarget(in Target a, in Target b)
		{
			var type = a.Type;
			if (type != b.Type)
				return false;

			switch (type)
			{
				case TargetType.Actor:
					return a.Actor == b.Actor;
				case TargetType.FrozenActor:
					return a.FrozenActor == b.FrozenActor;
				case TargetType.Terrain:
					// Force-fire ground targets have no actor identity; their ground point
					// (cell/sub-cell center) is the stable identity across Recalculate ticks.
					return a.CenterPosition == b.CenterPosition;
				default:
					return false;
			}
		}

		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel)
		{
			postFireCooldown = info.PostFireDelay;
			ResetCharge(self);
		}

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel) { }

		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			StopChargeSound();
		}

		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self)
		{
			StopChargeSound();
		}
	}
}
