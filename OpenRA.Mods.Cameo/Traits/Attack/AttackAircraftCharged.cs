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
using OpenRA.GameRules;
using OpenRA.Mods.Cameo.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[Desc("Aircraft attack that must hover stationary over its target and charge before firing.",
		"Charge progress is deterministic and tick-based; moving, losing the target, or becoming",
		"disabled resets the charge.")]
	public class AttackAircraftChargedInfo : AttackAircraftInfo
	{
		[Desc("Number of ticks of stationary charging required before firing.")]
		public readonly int ChargeTicks = 200;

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

			if (ChargeGlowMinAlpha < 0f || ChargeGlowMinAlpha > 1f)
				throw new YamlException("AttackAircraftCharged ChargeGlowMinAlpha must be between 0 and 1.");
		}
	}

	public class AttackAircraftCharged : AttackAircraft, INotifyAttack
	{
		readonly AttackAircraftChargedInfo info;

		[VerifySync]
		int chargeLevel;

		int chargeSerial;
		int chargingToken = Actor.InvalidConditionToken;
		bool charging;
		WPos lastPosition;

		public int ChargeLevel => chargeLevel;
		public int ChargeSerial => chargeSerial;
		public bool IsCharging => charging && chargeLevel > 0;

		public AttackAircraftCharged(Actor self, AttackAircraftChargedInfo info)
			: base(self, info)
		{
			this.info = info;
			lastPosition = self.CenterPosition;
		}

		protected override void Tick(Actor self)
		{
			if (IsTraitDisabled || IsTraitPaused)
			{
				ResetCharge(self);
				lastPosition = self.CenterPosition;
				base.Tick(self);
				return;
			}

			var currentPosition = self.CenterPosition;
			var moved = currentPosition != lastPosition;
			lastPosition = currentPosition;

			var reloading = false;
			foreach (var armament in Armaments)
			{
				if (!armament.IsTraitDisabled && armament.IsReloading)
				{
					reloading = true;
					break;
				}
			}

			var hadCharge = charging && chargeLevel > 0;
			var hasTarget = RequestedTarget.IsValidFor(self) || OpportunityTarget.IsValidFor(self);
			charging = !moved && !reloading && hasTarget && IsAiming;

			if (charging)
			{
				if (!hadCharge)
				{
					chargeSerial++;
					SpawnChargeGlow(self);
				}

				chargeLevel = Math.Min(info.ChargeTicks, chargeLevel + 1);
			}
			else
				chargeLevel = 0;

			UpdateChargingCondition(self);
			base.Tick(self);
		}

		protected override bool CanAttack(Actor self, in Target target)
		{
			return chargeLevel >= info.ChargeTicks && base.CanAttack(self, target);
		}

		void ResetCharge(Actor self)
		{
			charging = false;
			chargeLevel = 0;
			UpdateChargingCondition(self);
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

		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel)
		{
			ResetCharge(self);
		}

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel) { }
	}
}
