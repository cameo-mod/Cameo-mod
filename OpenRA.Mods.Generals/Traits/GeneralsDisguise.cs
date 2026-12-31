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
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.Cnc.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	/// <summary>The rules of the Bomb Truck's disguise that need no game world, so they can be tested.</summary>
	public static class GeneralsDisguiseRules
	{
		/// <summary>The original shows the copy's name and colour only to an active player who is not allied with the owner
		/// (InGameUI.cpp 2338, StealthUpdate.cpp changeVisualDisguise). Owner, allies, spectators and defeated players see the truck.
		/// Drawing only: never read by game logic.</summary>
		public static bool ViewerIsFooled(bool hasViewer, bool viewerDefeated, bool viewerIsAlly)
		{
			return hasViewer && !viewerDefeated && !viewerIsAlly;
		}

		/// <summary>The body sequence to draw for the copy, or null when the copied image cannot be drawn.</summary>
		public static string BodySequence(Func<string, bool> has, bool heavilyDamaged)
		{
			if (heavilyDamaged && has("damaged-idle"))
				return "damaged-idle";

			return has("idle") ? "idle" : null;
		}

		/// <summary>The copied turret's sequence, or null for a vehicle that is drawn without one.</summary>
		public static string TurretSequence(Func<string, bool> has, bool heavilyDamaged)
		{
			if (heavilyDamaged && has("damaged-turret"))
				return "damaged-turret";

			return has("turret") ? "turret" : null;
		}

		/// <summary>Retail copies ground vehicles only: no aircraft, no boats (ActionManager.cpp, SPECIAL_DISGUISE_AS_VEHICLE).</summary>
		public static bool CopyAllowed(bool aircraft, string locomotor, ICollection<string> boatLocomotors)
		{
			return !aircraft && (locomotor == null || !boatLocomotors.Contains(locomotor));
		}

		/// <summary>Retail measures to the current attack target only (RevealDistanceFromTarget).</summary>
		public static bool ShouldReveal(long distanceSquared, long revealDistance)
		{
			return distanceSquared <= revealDistance * revealDistance;
		}
	}

	/// <summary>What a detector took off: the copy to put on again once the truck has been clear of every detector for long enough.</summary>
	public sealed class GeneralsDisguiseMemory<T>
		where T : class
	{
		int clear;

		public T Copy { get; private set; }
		public bool Held => Copy != null;
		public int Clear => clear;

		public void Keep(T copy)
		{
			Copy = copy;
			clear = 0;
		}

		public void Forget()
		{
			Keep(null);
		}

		/// <summary>One tick while the truck is uncovered. Returns the copy to put on again, once: when no detector has had it for delay ticks.</summary>
		public T Tick(bool detected, int delay)
		{
			if (Copy == null)
				return null;

			if (detected)
			{
				clear = 0;
				return null;
			}

			if (++clear < delay)
				return null;

			var copy = Copy;
			Forget();
			return copy;
		}
	}

	/// <summary>One change of look, on or off. The look swaps half way through; the picture fades out before and in after
	/// (StealthUpdate.cpp 659-676). A new change replaces the one running.</summary>
	public sealed class GeneralsDisguiseChange<T>
		where T : class
	{
		int total;
		bool swapped;

		/// <summary>What is being copied; null while the disguise is being taken off.</summary>
		public T Target { get; private set; }
		public int Left { get; private set; }
		public int Total => total;
		public bool Active => Left > 0;
		public bool Revealing => Active && Target == null;

		public void Start(T target, int ticks)
		{
			Target = target;
			total = Math.Max(1, ticks);
			Left = total;
			swapped = false;
		}

		public void Cancel()
		{
			Target = null;
			Left = 0;
			total = 0;
			swapped = false;
		}

		/// <summary>True on the one tick at which the look swaps: once half of the ticks have passed.</summary>
		public bool Tick()
		{
			if (Left <= 0)
				return false;

			Left--;
			if (swapped || (total - Left) * 2 < total)
				return false;

			swapped = true;
			return true;
		}

		/// <summary>How solid the unit is drawn: 1 at the start and the end, 0 half way through. Drawing only.</summary>
		public float Opacity => Left <= 0 || total <= 0 ? 1f : Math.Abs(1f - 2f * (total - Left) / total);
	}

	// The original (ZeroHour GLAVehicle.ini, GLAVehicleBombTruck, StealthUpdate): DisguisesAsTeam, DisguiseTransitionTime = 2000,
	// DisguiseRevealTransitionTime = 1000, RevealDistanceFromTarget = 100, OrderIdleEnemiesToAttackMeUponReveal = Yes,
	// DisguiseFX and DisguiseRevealFX (FXList.ini: one light pulse, 255 255 128, radius 30, 500 ms). A stealth detector that
	// finds the truck takes the disguise off (StealthDetectorUpdate.cpp, StealthUpdate.cpp markAsDetected).
	[Desc("The GLA Bomb Truck's disguise on top of the engine's Disguise: the timed change and reveal with a fade and a light flash,",
		"the reveal near the ordered target, on attacking and near an enemy detector, the order for idle enemies at the reveal,",
		"the disguise put on again once it is clear of the detector,",
		"and a drawing that shows the copied body and turret. Set the engine Disguise's ValidRelationships and RevealDisguiseOn",
		"to None: the GeneralsDisguisePower button picks the vehicle and this trait takes the disguise off.")]
	public sealed class GeneralsDisguiseInfo : TraitInfo, Requires<DisguiseInfo>, Requires<RenderSpritesInfo>, Requires<BodyOrientationInfo>
	{
		[Desc("Ticks the change takes; the look swaps half way (retail 2000 ms).")]
		public readonly int TransitionTicks = 60;

		[Desc("Ticks the reveal takes; the look swaps half way (retail 1000 ms).")]
		public readonly int RevealTicks = 30;

		[Desc("The disguise drops when the truck is this close to the actor it was ordered to attack (retail 100).")]
		public readonly WDist RevealDistance = new(3470);

		[Desc("Target types that may be copied.")]
		public readonly BitSet<TargetableType> TargetTypes = new("VehicleDisguise");

		[Desc("Locomotors of boats, which may not be copied.")]
		public readonly HashSet<string> BoatLocomotors = new() { "naval", "lcraft" };

		[Desc("Voice phrase spoken for the disguise order.")]
		[VoiceReference]
		public readonly string Voice = "Action";

		[Desc("Orders that end the disguise at once and stop a change in progress (detonation).")]
		public readonly HashSet<string> EndOrders = new() { "GrantConditionOnDeploy" };

		[Desc("Detection types of enemy detectors that take the disguise off at any range.")]
		public readonly BitSet<DetectionType> DetectorTypes = new("Cloak");

		[Desc("Detection types that count only from GroundDetectorMinRange up: the short sense every infantryman has does not.")]
		public readonly BitSet<DetectionType> GroundDetectorTypes = new("GroundCloak");

		[Desc("Smallest detection range at which a GroundDetectorTypes detector takes the disguise off.")]
		public readonly WDist GroundDetectorMinRange = new(3072);

		[Desc("Ticks between looks for enemy detectors.")]
		public readonly int DetectorScanTicks = 15;

		[Desc("Ticks without any detector before an uncovered truck puts the same disguise on again (at normal speed 25 are one second).")]
		public readonly int RedisguiseDelay = 25;

		[GrantedConditionReference]
		[Desc("Condition held for SettleTicks when a disguise is put on again. The truck's Targetable trait must be off under it,",
			"so that attacks already running on the truck end.")]
		public readonly string SettleCondition = "disguise-settling";

		[Desc("Ticks SettleCondition is held.")]
		public readonly int SettleTicks = 2;

		[Desc("At the reveal, idle enemies that see the truck and can hit it attack it.")]
		public readonly bool OrderIdleEnemies = true;

		[Desc("Color of the light flash when the look swaps.")]
		public readonly Color PulseColor = Color.FromArgb(255, 255, 255, 128);

		[Desc("Size of the light flash, as a multiplier on the renderer's glow radius.")]
		public readonly float PulseScale = 0.8f;

		[Desc("Render frames the light flash takes to fade (retail 500 ms).")]
		public readonly int PulseFrames = 30;

		public override object Create(ActorInitializer init) { return new GeneralsDisguise(init.Self, this); }
	}

	public sealed class GeneralsDisguise : IResolveOrder, IOrderVoice, ITick, INotifyOwnerChanged, INotifyAttack, IRenderModifier, ISync
	{
		public const string OrderID = "GeneralsDisguise";

		/// <summary>What is copied, kept in case the copied vehicle dies while the change is running.</summary>
		sealed class Copy
		{
			public Actor Actor;
			public ActorInfo Info;
			public Player Owner;
		}

		readonly GeneralsDisguiseInfo info;
		readonly GeneralsDisguiseChange<Copy> change = new();
		readonly GeneralsDisguiseMemory<Copy> memory = new();
		Copy worn;

		// Drawing only; the engine's own picture name is used when this is null.
		string wornImage;
		bool puttingBack;
		int settle;
		int settleToken = Actor.InvalidConditionToken;
		Disguise disguise;
		BodyOrientation body;
		IFacing facing;
		Actor attackTarget;

		// The change in progress and the ordered target decide when the truck is disguised, so they are part of the sync hash.
		[VerifySync]
		int ChangeLeft => change.Left;

		[VerifySync]
		bool Revealing => change.Revealing;

		[VerifySync]
		Actor AttackTarget => attackTarget;

		[VerifySync]
		bool Uncovered => memory.Held;

		[VerifySync]
		int ClearTicks => memory.Clear;

		[VerifySync]
		int Settling => settle;

		// Drawing only. Nothing below is read by game logic.
		string drawnImage, drawnBody, drawnTurret;
		Animation bodyAnimation, turretAnimation;

		public GeneralsDisguise(Actor self, GeneralsDisguiseInfo info)
		{
			this.info = info;
		}

		Disguise Engine(Actor self)
		{
			return disguise ??= self.Trait<Disguise>();
		}

		/// <summary>May this truck copy that vehicle: the target type, no aircraft or boat, and a picture to draw.</summary>
		public bool CanCopy(Actor self, Actor target)
		{
			return target != self && !target.IsDead && target.IsInWorld && info.TargetTypes.Overlaps(target.GetAllTargetTypes()) && Drawable(self, target, info);
		}

		static bool Drawable(Actor self, Actor target, GeneralsDisguiseInfo info)
		{
			var locomotor = target.Info.TraitInfoOrDefault<MobileInfo>()?.Locomotor;
			if (!GeneralsDisguiseRules.CopyAllowed(target.Info.HasTraitInfo<AircraftInfo>(), locomotor, info.BoatLocomotors)
				|| !target.TraitsImplementing<ITooltip>().Any(t => t.IsTraitEnabled()))
				return false;

			var sprites = target.TraitOrDefault<RenderSprites>();
			if (sprites == null)
				return false;

			// HasSequence throws for an image with no sequences at all (a vehicle drawn from a model), so ask for the image first.
			var sequences = self.World.Map.Sequences;
			var image = sprites.GetImage(target);
			return sequences.Images.Contains(image) && sequences.HasSequence(image, "idle");
		}

		string IOrderVoice.VoicePhraseForOrder(Actor self, Order order)
		{
			if (order.OrderString != OrderID)
				return null;

			// A voice set without the phrase would stop the game, so ask first.
			return self.TraitsImplementing<IVoiced>().Any(v => v.HasVoice(self, info.Voice)) ? info.Voice : null;
		}

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (order.OrderString == OrderID)
			{
				var target = order.Target.Type == TargetType.Actor ? order.Target.Actor : null;
				// The order names any actor, so ask here too: the owner must see it now, not only when the button was clicked.
				if (target != null && target.CanBeViewedByPlayer(self.Owner) && CanCopy(self, target))
				{
					memory.Forget();
					puttingBack = false;
					change.Start(new Copy { Actor = target, Info = target.Info, Owner = target.Owner }, info.TransitionTicks);
				}
			}
			else if (info.EndOrders.Contains(order.OrderString))
				End(self);
			else if (order.OrderString == "Attack" || order.OrderString == "ForceAttack")
				attackTarget = order.Target.Type == TargetType.Actor ? order.Target.Actor : null;
			else if (order.OrderString == "Move" || order.OrderString == "AttackMove" || order.OrderString == "Stop" || order.OrderString == "Guard")
				attackTarget = null;
		}

		/// <summary>Takes the disguise off over the reveal time. Before the look has swapped there is nothing to take off.</summary>
		void Reveal(Actor self)
		{
			if (Engine(self).Disguised && !change.Revealing)
				change.Start(null, info.RevealTicks);
		}

		/// <summary>An attack, or the ordered target close by: the disguise comes off and is not put back.</summary>
		void RevealForGood(Actor self)
		{
			memory.Forget();
			if (puttingBack)
			{
				puttingBack = false;
				change.Cancel();
			}

			Reveal(self);
		}

		/// <summary>Drops the disguise and any change at once, and forgets what was copied.</summary>
		public void End(Actor self)
		{
			memory.Forget();
			puttingBack = false;
			change.Cancel();
			var engine = Engine(self);
			if (engine.Disguised)
			{
				engine.DisguiseAs((Actor)null);
				self.World.ScreenMap.AddOrUpdate(self);
			}
		}

		void INotifyOwnerChanged.OnOwnerChanged(Actor self, Player oldOwner, Player newOwner)
		{
			attackTarget = null;
			End(self);
		}

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel) { }

		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel)
		{
			RevealForGood(self);
		}

		void ITick.Tick(Actor self)
		{
			if (change.Tick())
				Swap(self);

			if (attackTarget != null && (attackTarget.IsDead || !attackTarget.IsInWorld))
				attackTarget = null;

			if ((Engine(self).Disguised || memory.Held || puttingBack) && !change.Revealing && TargetWithin(self, info.RevealDistance.Length))
				RevealForGood(self);

			if (settle > 0)
			{
				// Again on every settling tick: an attack that gives up during these ticks keeps the truck as its held target.
				ForgetTruck(self);
				if (--settle == 0 && settleToken != Actor.InvalidConditionToken)
					settleToken = self.RevokeCondition(settleToken);
			}

			Detectors(self);

			bodyAnimation?.Tick();
			turretAnimation?.Tick();
		}

		/// <summary>A detector takes the disguise off and keeps the copy; clear of every detector, the copy goes on again.</summary>
		void Detectors(Actor self)
		{
			if ((Engine(self).Disguised || puttingBack) && !change.Revealing && self.World.WorldTick % info.DetectorScanTicks == 0 && Detected(self, false))
			{
				// a newer order still changing counts: that is the vehicle the player last picked
				var copy = change.Active && change.Target != null ? change.Target : worn;
				if (copy != null)
					memory.Keep(copy);

				if (puttingBack)
				{
					puttingBack = false;
					change.Cancel();
				}

				Reveal(self);
				return;
			}

			if (!memory.Held || Engine(self).Disguised || change.Active)
				return;

			var again = memory.Tick(Detected(self, false), info.RedisguiseDelay);
			if (again != null)
			{
				puttingBack = true;
				change.Start(again, info.TransitionTicks);
			}
		}

		/// <summary>Attacks begun on the uncovered truck end when it puts its disguise on again: with the Targetable trait off for a
		/// moment no weapon can take it, and an aircraft still on its way there is told it has no target.</summary>
		void Settle(Actor self)
		{
			if (info.SettleTicks <= 0)
				return;

			settle = info.SettleTicks;
			if (settleToken == Actor.InvalidConditionToken)
				settleToken = self.GrantCondition(info.SettleCondition);

			ForgetTruck(self);
		}

		// Turrets and aircraft hold on to a target they were attacking and take it up again. Clearing it twice empties both the
		// requested and the held target, and leaves their orders as they are.
		static void ForgetTruck(Actor self)
		{
			foreach (var pair in self.World.ActorsWithTrait<AttackFollow>())
				if (!pair.Actor.IsDead && pair.Actor.IsInWorld && !pair.Actor.Owner.IsAlliedWith(self.Owner)
					&& (IsAt(pair.Trait.RequestedTarget, self)
						|| (pair.Trait.RequestedTarget.Type == TargetType.Invalid && IsAt(pair.Trait.OpportunityTarget, self))))
				{
					pair.Trait.ClearRequestedTarget();
					pair.Trait.ClearRequestedTarget();
				}
		}

		static bool IsAt(in Target target, Actor self)
		{
			return target.Type == TargetType.Actor && target.Actor == self;
		}

		/// <summary>Is the disguise off because a detector took it, to be put on again?</summary>
		public bool Held => memory.Held || puttingBack;

		/// <summary>Is a change or a reveal running?</summary>
		public bool Changing => change.Active;

		public WDist RevealDistance => info.RevealDistance;

		/// <summary>Is an enemy the truck is attacking (ordered, or picked up by itself) this close?</summary>
		public bool TargetWithin(Actor self, long distance)
		{
			if (Near(self, attackTarget, distance))
				return true;

			for (var activity = self.CurrentActivity; activity != null; activity = activity.NextActivity)
				foreach (var target in activity.GetTargets(self))
					if (target.Type == TargetType.Actor && !self.Owner.IsAlliedWith(target.Actor.Owner) && Near(self, target.Actor, distance))
						return true;

			return false;
		}

		static bool Near(Actor self, Actor other, long distance)
		{
			return other != null && !other.IsDead && other.IsInWorld
				&& GeneralsDisguiseRules.ShouldReveal((other.CenterPosition - self.CenterPosition).HorizontalLengthSquared, distance);
		}

		/// <summary>Is an enemy or neutral stealth detector within its range of the truck? With onlySeen, only detectors the owner can see.</summary>
		public bool Detected(Actor self, bool onlySeen)
		{
			foreach (var pair in self.World.ActorsWithTrait<DetectCloaked>())
			{
				var detector = pair.Actor;
				if (pair.Trait.IsTraitDisabled || !detector.IsInWorld || detector.IsDead || self.Owner.IsAlliedWith(detector.Owner)
					|| (onlySeen && !detector.CanBeViewedByPlayer(self.Owner)))
					continue;

				var types = pair.Trait.Info.DetectionTypes;
				var range = (long)pair.Trait.Range.Length;
				if (!types.Overlaps(info.DetectorTypes) && !(types.Overlaps(info.GroundDetectorTypes) && range >= info.GroundDetectorMinRange.Length))
					continue;

				if ((detector.CenterPosition - self.CenterPosition).HorizontalLengthSquared <= range * range)
					return true;
			}

			return false;
		}

		void Swap(Actor self)
		{
			var copy = change.Target;
			if (copy != null)
			{
				var target = copy.Actor;
				var alive = !target.IsDead && target.IsInWorld;
				var theirs = alive ? target.TraitOrDefault<Disguise>() : null;

				// The type and owner kept at the order are what the truck wears. The engine's copy of an actor takes the owner from the
				// target's tooltip instead, and a Mirage Tank standing as a tree answers that by who is looking, so the players' computers
				// would disagree. Only a target that is disguised itself, or a truck of our own (no disguise at all), goes the engine's way,
				// which reads no tooltip then.
				if (alive && ((theirs != null && theirs.Disguised) || (copy.Info == self.Info && copy.Owner == self.Owner)))
				{
					Engine(self).DisguiseAs(target);
					wornImage = null;
				}
				else
				{
					Engine(self).DisguiseAs(copy.Info, copy.Owner);

					// Drawing only: the picture the copied vehicle itself shows.
					wornImage = alive && Drawable(self, target, info) ? target.Trait<RenderSprites>().GetImage(target) : null;
				}

				worn = copy;
				if (puttingBack)
				{
					puttingBack = false;
					Settle(self);
				}
			}
			else
			{
				Engine(self).DisguiseAs((Actor)null);
				if (info.OrderIdleEnemies)
					SetIdleEnemiesOnMe(self);
			}

			// The copy may be larger or smaller than the truck: tell the screen map, then flash the light.
			self.World.ScreenMap.AddOrUpdate(self);
			if (Game.Settings.Graphics.LaserGlow && !self.World.FogObscures(self))
				self.World.WorldActor.TraitOrDefault<GlowRenderer>()?.RegisterGlow(self.CenterPosition, self.CenterPosition, info.PulseColor,
					info.PulseScale, info.PulseFrames);
		}

		/// <summary>The original wakes idle enemies that see the truck so that they look for a target at once.</summary>
		void SetIdleEnemiesOnMe(Actor self)
		{
			var target = Target.FromActor(self);
			foreach (var pair in self.World.ActorsWithTrait<AutoTarget>())
			{
				var enemy = pair.Actor;
				if (!enemy.IsInWorld || enemy.IsDead || !enemy.IsIdle || enemy.Owner.RelationshipWith(self.Owner) != PlayerRelationship.Enemy
					|| pair.Trait.IsTraitDisabled || pair.Trait.Stance <= UnitStance.ReturnFire)
					continue;

				// A parked jet does not take off for it.
				var aircraft = enemy.Info.TraitInfoOrDefault<AircraftInfo>();
				if ((aircraft != null && !aircraft.CanHover) || !self.CanBeViewedByPlayer(enemy.Owner))
					continue;

				var sight = 0L;
				foreach (var eyes in enemy.TraitsImplementing<RevealsShroud>())
					if (!eyes.IsTraitDisabled)
						sight = Math.Max(sight, eyes.Range.Length);

				if ((enemy.CenterPosition - self.CenterPosition).HorizontalLengthSquared > sight * sight)
					continue;

				foreach (var attack in enemy.TraitsImplementing<AttackBase>())
					if (!attack.IsTraitDisabled && attack is not IIndependentAutoTarget && attack.HasAnyValidWeapons(target))
						attack.AttackTarget(target, AttackSource.AutoTarget, false, pair.Trait.AllowMove);
			}
		}

		/// <summary>Is the player looking at the game one that sees the copy's name and colour? Never read by game logic.</summary>
		public bool ViewerIsFooled(Actor self)
		{
			var viewer = self.World.RenderPlayer;
			return Engine(self).Disguised && GeneralsDisguiseRules.ViewerIsFooled(viewer != null,
				viewer != null && viewer.WinState == WinState.Lost, viewer != null && self.Owner.IsAlliedWith(viewer));
		}

		IEnumerable<IRenderable> IRenderModifier.ModifyRender(Actor self, WorldRenderer wr, IEnumerable<IRenderable> r)
		{
			if (self.Disposed)
				return r;

			var engine = Engine(self);
			if (engine.Disguised && engine.AsSprite != null && engine.AsActor != null)
				r = DrawCopy(self, wr, engine) ?? r;

			var opacity = change.Opacity;
			if (opacity >= 1f)
				return r;

			return r.Select(x => x is IModifyableRenderable m ? m.WithAlpha(m.Alpha * opacity) : x);
		}

		IEnumerable<Rectangle> IRenderModifier.ModifyScreenBounds(Actor self, WorldRenderer wr, IEnumerable<Rectangle> bounds)
		{
			if (self.Disposed || !Engine(self).Disguised || !Animate(self))
				return bounds;

			return bounds.Append(bodyAnimation.ScreenBounds(wr, self.CenterPosition, WVec.Zero));
		}

		/// <summary>Makes the copy's animations match what is copied now. False when the copy cannot be drawn.</summary>
		bool Animate(Actor self)
		{
			var image = wornImage ?? Engine(self).AsSprite;
			var sequences = self.World.Map.Sequences;
			if (image == null || !sequences.Images.Contains(image))
				return false;

			var damaged = self.GetDamageState() >= DamageState.Heavy;
			var bodySequence = GeneralsDisguiseRules.BodySequence(s => sequences.HasSequence(image, s), damaged);
			if (bodySequence == null)
				return false;

			var turretSequence = GeneralsDisguiseRules.TurretSequence(s => sequences.HasSequence(image, s), damaged);
			if (image == drawnImage && bodySequence == drawnBody && turretSequence == drawnTurret)
				return true;

			drawnImage = image;
			drawnBody = bodySequence;
			drawnTurret = turretSequence;
			facing ??= self.TraitOrDefault<IFacing>();
			WAngle Angle() => facing?.Facing ?? WAngle.Zero;
			bodyAnimation = new Animation(self.World, image, Angle);
			bodyAnimation.PlayRepeating(bodySequence);
			turretAnimation = null;
			if (turretSequence != null)
			{
				turretAnimation = new Animation(self.World, image, Angle);
				turretAnimation.PlayRepeating(turretSequence);
			}

			return true;
		}

		/// <summary>The copied vehicle's pictures, or null to leave the truck drawn as itself. Never throws.</summary>
		List<IRenderable> DrawCopy(Actor self, WorldRenderer wr, Disguise engine)
		{
			if (!Animate(self))
				return null;

			var owner = ViewerIsFooled(self) ? engine.AsPlayer : self.Owner;
			var sprites = engine.AsActor.TraitInfoOrDefault<RenderSpritesInfo>();
			PaletteReference palette;
			try
			{
				palette = wr.Palette(sprites?.Palette ?? (sprites?.PlayerPalette ?? "player") + owner.InternalName);
			}
			catch (Exception e) when (e is InvalidOperationException || e is KeyNotFoundException || e is ArgumentException)
			{
				return null;
			}

			body ??= self.Trait<BodyOrientation>();
			var result = new List<IRenderable>(bodyAnimation.Render(self.CenterPosition, WVec.Zero, 0, palette));
			if (turretAnimation != null)
			{
				var offset = engine.TurretOffsets.Count > 0 ? engine.TurretOffsets[0] : WVec.Zero;
				var world = body.LocalToWorld(offset.Rotate(body.QuantizeOrientation(self.Orientation)));
				result.AddRange(turretAnimation.Render(self.CenterPosition, world, 1, palette));
			}

			return result;
		}

		/// <summary>The copy's selection box (decoration) or mouse area, so that the truck cannot be told from the vehicle it copies.
		/// False while the truck is drawn as itself.</summary>
		public bool TryCopyBounds(Actor self, WorldRenderer wr, bool decoration, out Polygon bounds)
		{
			bounds = default;
			if (self.Disposed)
				return false;

			var engine = Engine(self);
			if (!engine.Disguised || engine.AsActor == null || engine.AsActor == self.Info || !Animate(self))
				return false;

			var copied = engine.AsActor.TraitInfos<InteractableInfo>().FirstOrDefault();
			var centre = wr.ScreenPxPosition(self.CenterPosition);
			if (!decoration && copied?.Polygon != null)
			{
				var rect = new Polygon(copied.Polygon).BoundingRect;
				var shift = new int2(-rect.Width / 2, -rect.Height / 2);
				bounds = new Polygon(copied.Polygon.Select(v => centre + new int2((v.X + shift.X) * wr.TileSize.Width / wr.TileScale,
					(v.Y + shift.Y) * wr.TileSize.Height / wr.TileScale)).ToImmutableArray());
				return true;
			}

			var dims = copied == null ? default : decoration && copied.DecorationBounds != null ? copied.DecorationBounds : copied.Bounds;
			if (dims == null)
			{
				bounds = new Polygon(bodyAnimation.ScreenBounds(wr, self.CenterPosition, WVec.Zero));
				return true;
			}

			var size = new int2(dims[0].Length * wr.TileSize.Width / wr.TileScale, dims[1].Length * wr.TileSize.Height / wr.TileScale);
			var corner = centre - size / 2;
			if (dims.Length > 2)
				corner += new int2(dims[2].Length * wr.TileSize.Width / wr.TileScale, dims[3].Length * wr.TileSize.Height / wr.TileScale);

			bounds = new Polygon(new Rectangle(corner.X, corner.Y, size.X, size.Y));
			return true;
		}
	}
}
