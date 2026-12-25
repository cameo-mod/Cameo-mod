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
using System.Linq;
using OpenRA.Activities;
using OpenRA.GameRules;
using OpenRA.Graphics;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.AS.Warheads;
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	// Retail SpecialAbilityUpdate for remote charges: a limited number of charges of one's own, one per target, all set off together
	public sealed class RemoteChargeList<T>
		where T : class
	{
		readonly List<T> targets = new();

		public int Count => targets.Count;
		public IReadOnlyList<T> Targets => targets;

		public bool CanAdd(T target, int max)
		{
			return target != null && targets.Count < max && !targets.Contains(target);
		}

		public bool Add(T target, int max)
		{
			if (!CanAdd(target, max))
				return false;

			targets.Add(target);
			return true;
		}

		/// <summary>Drops the charges whose target is gone; the freed charges can be planted again.</summary>
		public void Prune(Func<T, bool> gone) { targets.RemoveAll(t => gone(t)); }

		public List<T> TakeAll()
		{
			var all = targets.ToList();
			targets.Clear();
			return all;
		}

		public void Clear() { targets.Clear(); }
	}

	[Desc("Retail's remote demo charges (Colonel Burton, the Demolition general's Jarmen Kell). The planter sticks a charge on an enemy or neutral",
		"structure or vehicle and sets all of them off with its Detonate Charges button. The charges are gone when the planter dies.",
		"Only the planter's side sees them (GeneralsRemoteChargeMarkers). A target carries one sticky charge of a planter, timed or remote, and the",
		"planter runs off after putting on either, unless it already has another order.")]
	public class GeneralsRemoteChargesInfo : ConditionalTraitInfo, Requires<MobileInfo>
	{
		[Desc("Retail MaxSpecialObjects.")]
		public readonly int MaxCharges = 8;

		[Desc("Retail UnpackTime 5500 ms.")]
		public readonly int PlantTicks = 138;

		[Desc("How close the planter must stand.")]
		public readonly WDist Range = new(1536);

		[WeaponReference]
		[FieldLoader.Require]
		[Desc("The explosion of one charge.")]
		public readonly string Weapon = null;

		[Desc("Retail: structures and vehicles.")]
		public readonly BitSet<TargetableType> TargetTypes = new("Structure", "Vehicle");

		[Desc("Relationships of the actors a charge can be stuck on.")]
		public readonly PlayerRelationship TargetRelationships = PlayerRelationship.Enemy | PlayerRelationship.Neutral;

		[GrantedConditionReference]
		[Desc("Condition while at least one charge is out.")]
		public readonly string ChargesOutCondition = "charges-out";

		[VoiceReference]
		[Desc("Voice phrase played when the order is given.")]
		public readonly string Voice = "Action";

		[Desc("Heard where a charge is stuck on.")]
		public readonly string PlantSound = null;

		[Desc("Heard where a charge goes off.")]
		public readonly string DetonateSound = null;


		[Desc("Retail FleeRangeAfterCompletion 100 (3400 as for the pack's other retail distances of 100). 0 stays put.")]
		public readonly WDist FleeDistance = new(3400);

		public override object Create(ActorInitializer init) { return new GeneralsRemoteCharges(this); }
	}

	public class GeneralsRemoteCharges : ConditionalTrait<GeneralsRemoteChargesInfo>, IResolveOrder, IOrderVoice, IIssueOrder, INotifyAttack,
		ITick, INotifyKilled, INotifyActorDisposing
	{
		public const string PlantOrder = "GeneralsPlantRemoteCharge";
		public const string DetonateOrder = "GeneralsDetonateCharges";

		readonly RemoteChargeList<Actor> charges = new();
		int token = Actor.InvalidConditionToken;

		public GeneralsRemoteCharges(GeneralsRemoteChargesInfo info)
			: base(info) { }

		public IReadOnlyList<Actor> Targets => charges.Targets;

		public bool CanPlant(Actor self, Actor target)
		{
			if (IsTraitDisabled || target == null || target == self || target.Disposed || target.IsDead || !target.IsInWorld)
				return false;

			if (!Info.TargetRelationships.HasRelationship(self.Owner.RelationshipWith(target.Owner)))
				return false;

			if (!Info.TargetTypes.Overlaps(target.GetEnabledTargetTypes()) || !charges.CanAdd(target, Info.MaxCharges))
				return false;

			// retail: not on a target that carries this planter's timed charge
			return !target.TraitsImplementing<DelayedWeaponAttachable>().Any(a => a.Container.Any(t => t.IsValid && t.AttachedBy == self));
		}

		public void Plant(Actor self, Actor target)
		{
			if (CanPlant(self, target) && charges.Add(target, Info.MaxCharges) && Info.PlantSound != null)
				Game.Sound.Play(SoundType.World, Info.PlantSound, target.CenterPosition);

			Update(self);
		}

		public void Detonate(Actor self)
		{
			var weapon = self.World.Map.Rules.Weapons[Info.Weapon.ToLowerInvariant()];
			foreach (var target in charges.TakeAll())
				if (!target.Disposed && !target.IsDead && target.IsInWorld)
				{
					if (Info.DetonateSound != null)
						Game.Sound.Play(SoundType.World, Info.DetonateSound, target.CenterPosition);

					weapon.Impact(Target.FromPos(target.CenterPosition), self);
				}

			Update(self);
		}

		void Update(Actor self)
		{
			if (charges.Count > 0 && token == Actor.InvalidConditionToken)
				token = self.GrantCondition(Info.ChargesOutCondition);
			else if (charges.Count == 0 && token != Actor.InvalidConditionToken)
				token = self.RevokeCondition(token);
		}

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (IsTraitDisabled)
				return;

			if (order.OrderString == PlantOrder && order.Target.Type == TargetType.Actor && CanPlant(self, order.Target.Actor))
				self.QueueActivity(order.Queued, new PlantRemoteCharge(this, order.Target));
			else if (order.OrderString == DetonateOrder && charges.Count > 0)
				Detonate(self);
		}

		// a timed charge is any weapon that sticks a delayed weapon on its target (the names differ between trees)
		static bool IsTimed(Armament a)
		{
			return a.Weapon.Warheads.Any(w => w is AttachDelayedWeaponWarhead);
		}

		// retail ActionManager: a target with this unit's remote charge takes no timed charge of it, so the cursor says no before the attack can
		IEnumerable<IOrderTargeter> IIssueOrder.Orders
		{
			get
			{
				if (!IsTraitDisabled)
					yield return new ChargedTargetTargeter(this);
			}
		}

		Order IIssueOrder.IssueOrder(Actor self, IOrderTargeter order, in Target target, bool queued)
		{
			// an order nothing answers
			return order is ChargedTargetTargeter ? new Order(order.OrderID, self, target, queued) : null;
		}

		bool BlocksTimedCharge(Actor self, Actor target)
		{
			return charges.Targets.Contains(target)
				&& self.TraitsImplementing<Armament>().Any(a => !a.IsTraitDisabled && IsTimed(a));
		}

		sealed class ChargedTargetTargeter : UnitOrderTargeter
		{
			readonly GeneralsRemoteCharges charges;

			public ChargedTargetTargeter(GeneralsRemoteCharges charges)
				: base("GeneralsChargeTaken", 20, "generic-blocked", true, true)
			{
				this.charges = charges;
			}

			public override bool CanTargetActor(Actor self, Actor target, TargetModifiers modifiers, ref string cursor)
			{
				return charges.BlocksTimedCharge(self, target);
			}

			public override bool CanTargetFrozenActor(Actor self, FrozenActor target, TargetModifiers modifiers, ref string cursor)
			{
				return false;
			}
		}

		// retail FleeRangeAfterCompletion: straight away from what was just charged
		public Activity FleeFrom(Actor self, WPos from)
		{
			if (Info.FleeDistance.Length <= 0 || self.CurrentActivity?.NextActivity != null)
				return null;

			var away = self.CenterPosition - from;
			var length = away.HorizontalLength;
			if (length == 0)
				return null;

			var goal = self.CenterPosition + new WVec(away.X * Info.FleeDistance.Length / length, away.Y * Info.FleeDistance.Length / length, 0);
			var cell = self.World.Map.CellContaining(goal);
			if (!self.World.Map.Contains(cell))
				return null;

			return self.Trait<Mobile>().MoveTo(cell, 1, evaluateNearestMovableCell: true);
		}

		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel)
		{
			if (IsTraitDisabled || !IsTimed(a))
				return;

			var from = target.CenterPosition;
			self.World.AddFrameEndTask(_ =>
			{
				if (self.IsDead || self.Disposed || !self.IsInWorld)
					return;

				var run = FleeFrom(self, from);
				if (run != null)
					self.QueueActivity(run);
			});
		}

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel) { }

		string IOrderVoice.VoicePhraseForOrder(Actor self, Order order)
		{
			return order.OrderString == PlantOrder ? Info.Voice : null;
		}

		void ITick.Tick(Actor self)
		{
			charges.Prune(t => t.Disposed || t.IsDead);
			Update(self);
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e) { charges.Clear(); }

		void INotifyActorDisposing.Disposing(Actor self) { charges.Clear(); }
	}

	public class PlantRemoteCharge : Activity
	{
		readonly GeneralsRemoteCharges charges;
		readonly Target target;
		int progress;
		bool planted;

		public PlantRemoteCharge(GeneralsRemoteCharges charges, in Target target)
		{
			this.charges = charges;
			this.target = target;
		}

		public override bool Tick(Actor self)
		{
			// the run afterwards is this activity's child, so reaching this again means it is over
			if (IsCanceling || planted || target.Type != TargetType.Actor || !charges.CanPlant(self, target.Actor))
				return true;

			// beside the footprint is close enough: a move to within range only looks at cells near the middle, and a large building
			// has none open there
			if (!target.IsInRange(self.CenterPosition, charges.Info.Range)
				&& !OpenRA.Mods.Common.Util.AdjacentCells(self.World, target).Contains(self.Location))
			{
				progress = 0;
				QueueChild(self.Trait<Mobile>().MoveToTarget(self, target));
				return false;
			}

			if (++progress < charges.Info.PlantTicks)
				return false;

			charges.Plant(self, target.Actor);
			planted = true;
			var run = charges.FleeFrom(self, target.CenterPosition);
			if (run == null)
				return true;

			QueueChild(run);
			return false;
		}
	}

	[TraitLocation(SystemActors.World)]
	[Desc("Marks the targets of remote charges for the planter's side and spectators; enemies see nothing.")]
	public class GeneralsRemoteChargeMarkersInfo : TraitInfo
	{
		[Desc("Font of the mark drawn over a charged actor.")]
		public readonly string Font = "TinyBold";
		[Desc("Text of the mark drawn over a charged actor.")]
		public readonly string Text = "C4";
		[Desc("Color of the mark.")]
		public readonly Color Color = Color.White;

		public override object Create(ActorInitializer init) { return new GeneralsRemoteChargeMarkers(this); }
	}

	public class GeneralsRemoteChargeMarkers : IRenderAnnotations
	{
		readonly GeneralsRemoteChargeMarkersInfo info;

		public GeneralsRemoteChargeMarkers(GeneralsRemoteChargeMarkersInfo info)
		{
			this.info = info;
		}

		bool IRenderAnnotations.SpatiallyPartitionable => false;

		IEnumerable<IRenderable> IRenderAnnotations.RenderAnnotations(Actor self, WorldRenderer wr)
		{
			var viewer = self.World.RenderPlayer;
			foreach (var planter in self.World.ActorsWithTrait<GeneralsRemoteCharges>())
			{
				if (viewer != null && !planter.Actor.Owner.IsAlliedWith(viewer))
					continue;

				foreach (var target in planter.Trait.Targets)
					if (target.IsInWorld && !target.IsDead && !self.World.FogObscures(target))
						yield return new TextAnnotationRenderable(Game.Renderer.Fonts[info.Font], target.CenterPosition, 0, info.Color, info.Text);
			}
		}
	}

	[Desc("The Remote Demo Charge button: pick a structure or vehicle and every selected planter of yours sticks a charge on it; with none selected,",
		"the button's own unit does.")]
	public sealed class GeneralsRemoteChargePowerInfo : SupportPowerInfo, Requires<GeneralsRemoteChargesInfo>
	{
		public override object Create(ActorInitializer init) { return new GeneralsRemoteChargePower(init.Self, this); }
	}

	[Desc("The Detonate Charges button, a button of its own as in retail: no target; sets off every charge of the selected planters, or of all of this",
		"player's planters with none selected. Greyed (paused by the rules) while no charge is out.")]
	public sealed class GeneralsDetonateChargesPowerInfo : SupportPowerInfo, Requires<GeneralsRemoteChargesInfo>
	{
		public override object Create(ActorInitializer init) { return new GeneralsDetonateChargesPower(init.Self, this); }
	}

	public sealed class GeneralsDetonateChargesPower : SupportPower
	{
		public GeneralsDetonateChargesPower(Actor self, GeneralsDetonateChargesPowerInfo info)
			: base(self, info) { }

		public override void SelectTarget(Actor self, string order, SupportPowerManager manager)
		{
			var world = self.World;
			bool Loaded(Actor a) => a.Owner == self.Owner && a.IsInWorld && !a.IsDead
				&& a.TraitsImplementing<GeneralsRemoteCharges>().Any(t => !t.IsTraitDisabled && t.Targets.Count > 0);

			// selected planters only; a selected planter with nothing out does not fall back to everybody else's
			var selected = GeneralsPickerGroup.Copy(world.Selection.Actors, (world.OrderGenerator as GeneralsPickActor)?.Group)
				.Where(a => a.Owner == self.Owner && !a.IsDead && a.TraitsImplementing<GeneralsRemoteCharges>().Any()).ToList();
			var planters = selected.Count > 0 ? selected.Where(Loaded) : world.ActorsWithTrait<GeneralsRemoteCharges>().Select(p => p.Actor).Where(Loaded);
			foreach (var p in planters.ToList())
				world.IssueOrder(new Order(GeneralsRemoteCharges.DetonateOrder, p, false));
		}
	}

	public sealed class GeneralsRemoteChargePower : SupportPower
	{
		readonly GeneralsRemoteChargePowerInfo info;

		public GeneralsRemoteChargePower(Actor self, GeneralsRemoteChargePowerInfo info)
			: base(self, info)
		{
			this.info = info;
		}

		public override void SelectTarget(Actor self, string order, SupportPowerManager manager)
		{
			self.World.OrderGenerator = new GeneralsPickActor(self, order, manager, info.Cursor, info.BlockedCursor, GeneralsRemoteCharges.PlantOrder,
				u => u.TraitsImplementing<GeneralsRemoteCharges>().Any(t => !t.IsTraitDisabled),
				(u, target) => u.Trait<GeneralsRemoteCharges>().CanPlant(u, target));
		}
	}

	/// <summary>With the classic mouse style the engine clears the selection when a picker opens, so the selected units are copied first.</summary>
	public static class GeneralsPickerGroup
	{
		/// <summary>The copy a picker takes as it opens: the selection, or what the picker already open holds (the selection is cleared by then).</summary>
		public static IReadOnlyList<T> Copy<T>(IEnumerable<T> selection, IReadOnlyList<T> open)
		{
			var now = selection.ToList();
			return now.Count > 0 ? now : open ?? new List<T>();
		}

		/// <summary>Who takes the order: the selection when there is one, else the copy.</summary>
		public static IEnumerable<T> Chosen<T>(IEnumerable<T> selection, IReadOnlyList<T> copied)
		{
			return selection.Any() ? selection : copied;
		}
	}

	// A panel button's target cursor: every selected unit that has the ability gets the order; with none selected, the button's own unit does
	public sealed class GeneralsPickActor : OrderGenerator
	{
		public readonly IReadOnlyList<Actor> Group;
		readonly Actor owner;
		readonly string power;
		readonly string order;
		readonly string cursor;
		readonly string blockedCursor;
		readonly SupportPowerManager manager;
		readonly Func<Actor, bool> has;
		readonly Func<Actor, Actor, bool> can;

		protected override MouseActionType ActionType => MouseActionType.SupportPower;

		public GeneralsPickActor(Actor owner, string power, SupportPowerManager manager, string cursor, string blockedCursor, string order,
			Func<Actor, bool> has, Func<Actor, Actor, bool> can)
			// the copy is taken in the arguments, before the base constructor of the other constructor clears the selection
			: this(owner, power, manager, cursor, blockedCursor, order, has, can,
				GeneralsPickerGroup.Copy(owner.World.Selection.Actors, (owner.World.OrderGenerator as GeneralsPickActor)?.Group)) { }

		GeneralsPickActor(Actor owner, string power, SupportPowerManager manager, string cursor, string blockedCursor, string order,
			Func<Actor, bool> has, Func<Actor, Actor, bool> can, IReadOnlyList<Actor> group)
			: base(owner.World)
		{
			Group = group;
			this.owner = owner;
			this.power = power;
			this.manager = manager;
			this.cursor = cursor;
			this.blockedCursor = blockedCursor;
			this.order = order;
			this.has = has;
			this.can = can;
		}

		Actor[] Users(World world)
		{
			var selected = GeneralsPickerGroup.Chosen(world.Selection.Actors, Group)
				.Where(a => a.Owner == owner.Owner && a.IsInWorld && !a.IsDead && has(a)).ToArray();
			return selected.Length > 0 ? selected : new[] { owner };
		}

		Actor UnderCursor(World world, MouseInput mi)
		{
			var users = Users(world);
			return world.ScreenMap.ActorsAtMouse(mi).Select(a => a.Actor)
				.FirstOrDefault(a => !world.FogObscures(a) && users.Any(u => can(u, a)));
		}

		protected override IEnumerable<Order> OrderInner(World world, CPos cell, int2 worldPixel, MouseInput mi)
		{
			if (mi.Button == Game.Settings.Game.ResolveCancelButton(MouseActionType.SupportPower))
			{
				world.CancelInputMode();
				yield break;
			}

			var target = UnderCursor(world, mi);
			if (target == null)
				yield break;

			world.CancelInputMode();
			foreach (var u in Users(world))
				yield return new Order(order, u, Target.FromActor(target), false);
		}

		protected override void Tick(World world)
		{
			if (!owner.IsInWorld || owner.IsDead || !manager.Powers.TryGetValue(power, out var p) || !p.Active)
				world.CancelInputMode();
		}

		protected override IEnumerable<IRenderable> Render(WorldRenderer wr, World world) { yield break; }
		protected override IEnumerable<IRenderable> RenderAboveShroud(WorldRenderer wr, World world) { yield break; }
		protected override IEnumerable<IRenderable> RenderAnnotations(WorldRenderer wr, World world) { yield break; }

		protected override string GetCursor(World world, CPos cell, int2 worldPixel, MouseInput mi)
		{
			return UnderCursor(world, mi) != null ? cursor : blockedCursor;
		}
	}
}
