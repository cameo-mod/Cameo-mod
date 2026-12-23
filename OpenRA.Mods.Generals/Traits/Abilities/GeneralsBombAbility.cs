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
using OpenRA.Graphics;
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("One drop-the-bomb order for an actor with several bomb armaments of which one is switched on by condition (the China Helix: napalm,",
		"black napalm, nuke). The ability takes whichever of ArmamentNames is enabled at the moment, so two armaments may share a name and",
		"the order of the yaml does not matter. A finished burst ends the order: one bomb an order.")]
	public class GeneralsBombAbilityInfo : PausableConditionalTraitInfo, Requires<AttackBaseInfo>
	{
		[FieldLoader.Require]
		[Desc("Names of the bomb armaments. The first of them that is enabled is the loaded one.")]
		public readonly string[] ArmamentNames = Array.Empty<string>();

		[CursorReference]
		[Desc("Cursor to display when able to deploy the actor.")]
		public readonly string DeployCursor = "deploy";

		[CursorReference]
		[Desc("Cursor to display when unable to deploy the actor.")]
		public readonly string DeployBlockedCursor = "deploy-blocked";

		[CursorReference]
		[Desc("Cursor over a place the bomb can be ordered to.")]
		public readonly string TargetCursor = "ability";

		[CursorReference]
		[Desc("Cursor over a place it cannot.")]
		public readonly string TargetBlockedCursor = "move-blocked";

		[Desc("Range circle color.")]
		public readonly Color CircleColor = Color.FromArgb(128, Color.LawnGreen);

		[Desc("Range circle line width in pixels.")]
		public readonly float CircleWidth = 1;

		[Desc("Range circle border color.")]
		public readonly Color CircleBorderColor = Color.FromArgb(96, Color.Black);

		[Desc("Range circle border width in pixels.")]
		public readonly float CircleBorderWidth = 3;

		[Desc("Color to use for the target line.")]
		public readonly Color TargetLineColor = Color.Magenta;

		[Desc("If true allow targeting in shroud.")]
		public readonly bool CanTargetShroud = true;

		[GrantedConditionReference]
		[Desc("Condition to apply while the bombing order is carried out.")]
		public readonly string ActiveCondition = null;

		[VoiceReference]
		[Desc("Voice for the order.")]
		public readonly string Voice = "Action";

		[Desc("Only selected actors of the same type are ordered together.")]
		public readonly string Type = null;

		public override object Create(ActorInitializer init) { return new GeneralsBombAbility(this); }
	}

	public class GeneralsBombAbility : PausableConditionalTrait<GeneralsBombAbilityInfo>, IIssueOrder, IResolveOrder, IOrderVoice,
		IIssueDeployOrder, INotifyBurstComplete
	{
		public const string DeployOrder = "GeneralsBombDeploy";
		public const string AttackOrder = "GeneralsBombAttack";

		Armament[] bombs;
		AttackBase attack;
		int conditionToken = Actor.InvalidConditionToken;

		public GeneralsBombAbility(GeneralsBombAbilityInfo info)
			: base(info) { }

		protected override void Created(Actor self)
		{
			// read after every trait of the actor exists, so no file order matters
			bombs = self.TraitsImplementing<Armament>().Where(a => Info.ArmamentNames.Contains(a.Info.Name)).ToArray();
			// A Helix also carries the attack its riders shoot with, so there is no one attack trait to ask for: the bombs are the helicopter's.
			attack = Own(self.TraitsImplementing<AttackBase>().ToArray(), a => a is AttackAircraft);
			base.Created(self);
		}

		/// <summary>The armament in use: the first enabled one, or -1 when none is.</summary>
		public static T Own<T>(T[] attacks, Func<T, bool> flies) where T : class => attacks.FirstOrDefault(flies) ?? attacks[0];

		public static int LoadedIndex(IReadOnlyList<bool> disabled)
		{
			for (var i = 0; i < disabled.Count; i++)
				if (!disabled[i])
					return i;

			return -1;
		}

		public Armament Loaded
		{
			get
			{
				var i = LoadedIndex(bombs.Select(a => a.IsTraitDisabled).ToArray());
				return i < 0 ? null : bombs[i];
			}
		}

		public bool IsAvailable
		{
			get
			{
				if (IsTraitDisabled || IsTraitPaused)
					return false;

				var loaded = Loaded;
				return loaded != null && !loaded.IsReloading;
			}
		}

		Order IIssueDeployOrder.IssueDeployOrder(Actor self, bool queued)
		{
			// the deploy key opens target picking; the order returned only tells the engine the key was used
			if (IsAvailable)
				Pick(self);

			return new Order(DeployOrder, self, Target.Invalid, queued);
		}

		bool IIssueDeployOrder.CanIssueDeployOrder(Actor self, bool queued) { return !IsTraitPaused && !IsTraitDisabled; }

		IEnumerable<IOrderTargeter> IIssueOrder.Orders
		{
			get
			{
				if (!IsTraitDisabled)
					yield return new DeployOrderTargeter(DeployOrder, 5, () => IsAvailable ? Info.DeployCursor : Info.DeployBlockedCursor);
			}
		}

		Order IIssueOrder.IssueOrder(Actor self, IOrderTargeter order, in Target target, bool queued)
		{
			if (order.OrderID != DeployOrder)
				return null;

			if (IsAvailable)
				Pick(self);

			return new Order(DeployOrder, self, Target.Invalid, queued);
		}

		// With classic mouse control, starting to pick a target clears the selection, and the deploy key reaches the selected actors one
		// after another: the picker therefore keeps the group it found, and the next one takes it over.
		void Pick(Actor self)
		{
			var world = self.World;
			var group = world.Selection.Actors.Any() ? world.Selection.Actors.ToList()
				: world.OrderGenerator is Picker open ? open.Group.ToList() : new List<Actor>();
			world.OrderGenerator = new Picker(self, this, group);
		}

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (IsTraitDisabled)
				return;

			if (order.OrderString == AttackOrder && order.Target.Type != TargetType.Invalid)
			{
				if (conditionToken == Actor.InvalidConditionToken && Info.ActiveCondition != null)
					conditionToken = self.GrantCondition(Info.ActiveCondition);

				attack.AttackTarget(order.Target, AttackSource.Default, false, true, true, Info.TargetLineColor);
			}
			else
				Stand(self);
		}

		string IOrderVoice.VoicePhraseForOrder(Actor self, Order order)
		{
			return order.OrderString == AttackOrder ? Info.Voice : null;
		}

		void Stand(Actor self)
		{
			if (conditionToken != Actor.InvalidConditionToken)
				conditionToken = self.RevokeCondition(conditionToken);
		}

		void INotifyBurstComplete.FiredBurst(Actor self, in Target target, Armament a)
		{
			if (!bombs.Contains(a))
				return;

			if (target.Type == TargetType.Terrain || target.Type == TargetType.Invalid)
				self.CancelActivity();

			Stand(self);
		}

		// Target picking. It runs on the clicking player's machine only and does nothing but issue orders.
		sealed class Picker : OrderGenerator
		{
			readonly Actor self;
			readonly GeneralsBombAbility ability;

			public readonly List<Actor> Group;

			public Picker(Actor self, GeneralsBombAbility ability, List<Actor> group)
				: base(self.World)
			{
				this.self = self;
				this.ability = ability;
				Group = group;
			}

			protected override MouseActionType ActionType => MouseActionType.SupportPower;

			// this actor and every other one of the group (the selection, or what it held when picking began) with a bomb ready
			IEnumerable<(Actor Actor, GeneralsBombAbility Ability)> Ready(World world)
			{
				var seen = new HashSet<Actor>();
				var others = world.Selection.Actors.Any() ? world.Selection.Actors : Group;
				foreach (var actor in others.Prepend(self))
				{
					if (!seen.Add(actor) || actor.Disposed || !actor.IsInWorld || actor.Owner != self.Owner)
						continue;

					foreach (var peer in actor.TraitsImplementing<GeneralsBombAbility>())
						if (peer.Info.Type == ability.Info.Type && peer.IsAvailable)
							yield return (actor, peer);
				}
			}

			protected override IEnumerable<Order> OrderInner(World world, CPos cell, int2 worldPixel, MouseInput mi)
			{
				if (mi.Button == Game.Settings.Game.ResolveCancelButton(MouseActionType.SupportPower))
				{
					world.CancelInputMode();
					yield break;
				}

				var ready = Ready(world).ToArray();
				if (ready.Length == 0 || !(ability.Info.CanTargetShroud || self.Owner.Shroud.IsExplored(cell)))
					yield break;

				world.CancelInputMode();
				var under = world.ScreenMap.ActorsAtMouse(mi).Select(a => a.Actor).FirstOrDefault(a => !world.FogObscures(a));
				var target = under != null ? Target.FromActor(under) : Target.FromCell(world, cell);
				var queued = mi.Modifiers.HasModifier(Modifiers.Shift);
				foreach (var (actor, _) in ready)
					yield return new Order(AttackOrder, actor, target, queued);
			}

			protected override void SelectionChanged(World world, IEnumerable<Actor> selected)
			{
				if (!selected.Contains(self))
					world.CancelInputMode();
			}

			protected override void Tick(World world)
			{
				if (ability.IsTraitDisabled || ability.IsTraitPaused)
					world.CancelInputMode();
			}

			protected override IEnumerable<IRenderable> Render(WorldRenderer wr, World world) { yield break; }

			protected override IEnumerable<IRenderable> RenderAboveShroud(WorldRenderer wr, World world) { yield break; }

			protected override IEnumerable<IRenderable> RenderAnnotations(WorldRenderer wr, World world)
			{
				if (self.Owner != world.LocalPlayer)
					yield break;

				foreach (var (actor, peer) in Ready(world))
				{
					var range = peer.Loaded.MaxRange();
					if (range == WDist.Zero)
						continue;

					yield return new RangeCircleAnnotationRenderable(
						actor.CenterPosition + new WVec(0, actor.CenterPosition.Z, 0), range, 0,
						peer.Info.CircleColor, peer.Info.CircleWidth, peer.Info.CircleBorderColor, peer.Info.CircleBorderWidth);
				}
			}

			protected override string GetCursor(World world, CPos cell, int2 worldPixel, MouseInput mi)
			{
				return Ready(world).Any() && (ability.Info.CanTargetShroud || self.Owner.Shroud.IsExplored(cell))
					? ability.Info.TargetCursor : ability.Info.TargetBlockedCursor;
			}
		}
	}
}
