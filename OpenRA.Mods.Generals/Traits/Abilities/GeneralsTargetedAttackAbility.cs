#region Copyright & License Information
/*
 * Based on OpenRA Combined Arms' TargetedAttackAbility.
 * This file is part of OpenRA and is licensed under the GNU General Public License.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Issues an explicit attack using the named Generals ability armaments. A terminal burst ends the order.")]
	public class GeneralsTargetedAttackAbilityInfo : PausableConditionalTraitInfo, Requires<AttackFrontalInfo>
	{
		[FieldLoader.Require]
		[GrantedConditionReference]
		[Desc("Condition the actor has while it carries out the attack.")]
		public readonly string ActiveCondition = null;

		[FieldLoader.Require]
		[Desc("Armaments whose completed burst finishes the ability.")]
		public readonly string[] ArmamentNames = Array.Empty<string>();

		[Desc("Additional armaments that may fire while the ability charges.")]
		public readonly string[] ChargeArmamentNames = Array.Empty<string>();

		[Desc("Allowed relationships for the ability. Individual armament target restrictions also apply.")]
		public readonly PlayerRelationship TargetRelationships = PlayerRelationship.Enemy;

		[Desc("Only actors with the same type receive a group order.")]
		public readonly string Type = null;

		[VoiceReference]
		[Desc("Voice phrase played when the order is given.")]
		public readonly string Voice = "Action";

		[CursorReference]
		[Desc("Cursor of the deploy click that picks this attack.")]
		public readonly string DeployCursor = "deploy";

		[CursorReference]
		[Desc("Cursor of the deploy click while the attack is not available.")]
		public readonly string DeployBlockedCursor = "deploy-blocked";

		[CursorReference]
		[Desc("Cursor over a target the attack accepts.")]
		public readonly string TargetCursor = "ability";

		[CursorReference]
		[Desc("Cursor over anything the attack does not accept.")]
		public readonly string TargetBlockedCursor = "move-blocked";

		[Desc("Color of the range circle shown while the target is picked.")]
		public readonly Color CircleColor = Color.FromArgb(128, Color.LawnGreen);
		[Desc("Color of the order's target line.")]
		public readonly Color TargetLineColor = Color.Magenta;
		[Desc("Whether a target in unexplored ground may be picked.")]
		public readonly bool CanTargetShroud = true;

		public override object Create(ActorInitializer init) => new GeneralsTargetedAttackAbility(init.Self, this);
	}

	public class GeneralsTargetedAttackAbility : PausableConditionalTrait<GeneralsTargetedAttackAbilityInfo>,
		IIssueOrder, IResolveOrder, IIssueDeployOrder, IOrderVoice, INotifyBurstComplete
	{
		const string DeployOrder = "GeneralsTargetedAttackAbilityDeploy";
		const string AttackOrder = "GeneralsTargetedAttackAbilityAttack";

		readonly Armament[] terminal;
		readonly HashSet<Armament> allowed;
		AbilityAttack active;

		public GeneralsTargetedAttackAbility(Actor self, GeneralsTargetedAttackAbilityInfo info)
			: base(info)
		{
			var armaments = self.TraitsImplementing<Armament>().ToArray();
			terminal = armaments.Where(a => info.ArmamentNames.Contains(a.Info.Name)).ToArray();
			if (terminal.Length == 0)
				throw new YamlException($"GeneralsTargetedAttackAbility on {self.Info.Name} has no terminal armament.");

			allowed = armaments.Where(a => info.ArmamentNames.Contains(a.Info.Name) ||
				info.ChargeArmamentNames.Contains(a.Info.Name)).ToHashSet();
		}

		bool Enabled => !IsTraitDisabled && !IsTraitPaused;
		bool Available => Enabled && terminal.Any(a => !a.IsTraitDisabled && !a.IsReloading);

		bool CanTarget(Actor self, in Target target)
		{
			if (!Enabled || !target.IsValidFor(self))
				return false;

			var owner = target.Type == TargetType.Actor ? target.Actor.Owner
				: target.Type == TargetType.FrozenActor ? target.FrozenActor.Owner : null;
			if (owner == null)
				return false;

			var relation = self.Owner.RelationshipWith(owner);
			if (!Info.TargetRelationships.HasRelationship(relation))
				return false;

			foreach (var armament in terminal)
				if (!armament.IsTraitDisabled && armament.Info.ForceTargetRelationships.HasRelationship(relation)
					&& armament.Weapon.IsValidAgainst(target, self.World, self))
					return true;

			return false;
		}

		WDist MaxRange() => allowed.Where(a => !a.IsTraitDisabled).Select(a => a.MaxRange()).DefaultIfEmpty(WDist.Zero).Max();

		Order BeginTargeting(Actor self, bool queued)
		{
			if (Available)
				self.World.OrderGenerator = new Targeter(self, this);

			return new Order(DeployOrder, self, Target.Invalid, queued);
		}

		public IEnumerable<IOrderTargeter> Orders
		{
			get
			{
				if (!IsTraitDisabled)
					yield return new DeployOrderTargeter(DeployOrder, 5, () => Available ? Info.DeployCursor : Info.DeployBlockedCursor);
			}
		}

		Order IIssueOrder.IssueOrder(Actor self, IOrderTargeter order, in Target target, bool queued) =>
			order.OrderID == DeployOrder ? BeginTargeting(self, queued) : null;

		Order IIssueDeployOrder.IssueDeployOrder(Actor self, bool queued) => BeginTargeting(self, queued);
		bool IIssueDeployOrder.CanIssueDeployOrder(Actor self, bool queued) => Available;

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (order.OrderString != AttackOrder || !CanTarget(self, order.Target))
				return;

			self.QueueActivity(order.Queued, new AbilityAttack(self, this, order.Target));
			self.ShowTargetLines();
		}

		string IOrderVoice.VoicePhraseForOrder(Actor self, Order order)
		{
			if (order.OrderString != AttackOrder || !CanTarget(self, order.Target))
				return null;

			// An armament that declares its own line says it for the targets it can hit (retail's Black Lotus building hack).
			var target = order.Target;
			var own = terminal.FirstOrDefault(a => !a.IsTraitDisabled && a.Info.Voice != null && a.Weapon.IsValidAgainst(target, self.World, self));
			return own != null ? own.Info.Voice : Info.Voice;
		}

		void INotifyBurstComplete.FiredBurst(Actor self, in Target target, Armament armament)
		{
			if (active != null && terminal.Contains(armament))
				active.BurstCompleted(armament);
		}

		// Reuse frontal aiming and approach. Restrict the actual fire loop to the
		// selected ability: the ordinary rifle and other armaments cannot fire here.
		sealed class AbilityAttack : Attack
		{
			readonly GeneralsTargetedAttackAbility ability;
			readonly IFacing facing;
			readonly Player owner;
			int token = Actor.InvalidConditionToken;
			Armament firing;
			bool completed;

			public AbilityAttack(Actor self, GeneralsTargetedAttackAbility ability, in Target target)
				: base(self, target, true, true, ability.Info.TargetLineColor)
			{
				this.ability = ability;
				facing = self.Trait<IFacing>();
				owner = self.Owner;
			}

			protected override void OnFirstRun(Actor self)
			{
				if (self.Owner == owner && ability.CanTarget(self, target))
				{
					ability.active = this;
					token = self.GrantCondition(ability.Info.ActiveCondition);
				}
			}

			public override bool Tick(Actor self)
			{
				if (completed || token == Actor.InvalidConditionToken || self.Owner != owner || !ability.CanTarget(self, target))
					Cancel(self, true);

				return base.Tick(self);
			}

			protected override void DoAttack(Actor self, AttackFrontal attack, IEnumerable<Armament> armaments)
			{
				if (attack.IsTraitPaused || !ability.CanTarget(self, target))
					return;

				foreach (var armament in armaments)
				{
					if (!ability.allowed.Contains(armament))
						continue;

					firing = armament;
					armament.CheckFire(self, facing, target);
					firing = null;

					if (completed)
						break;
				}
			}

			public void BurstCompleted(Armament armament)
			{
				if (firing == armament)
					completed = true;
			}

			void Release(Actor self)
			{
				if (ability.active == this)
					ability.active = null;
				if (token != Actor.InvalidConditionToken)
					token = self.RevokeCondition(token);
			}

			public override void Cancel(Actor self, bool keepQueue = false)
			{
				base.Cancel(self, keepQueue);
				Release(self);
			}

			protected override void OnLastRun(Actor self)
			{
				Release(self);
				base.OnLastRun(self);
			}

			protected override void OnActorDispose(Actor self) => Release(self);
		}

		sealed class Targeter : OrderGenerator
		{
			readonly Actor self;
			readonly GeneralsTargetedAttackAbility ability;

			protected override MouseActionType ActionType => MouseActionType.SupportPower;

			readonly IReadOnlyList<Actor> group;

			// one deploy command over several units opens the picker once for each; the copy passes from one to the next
			public Targeter(Actor self, GeneralsTargetedAttackAbility ability)
				: this(self, ability, GeneralsPickerGroup.Copy(self.World.Selection.Actors, (self.World.OrderGenerator as Targeter)?.group)) { }

			Targeter(Actor self, GeneralsTargetedAttackAbility ability, IReadOnlyList<Actor> group)
				: base(self.World)
			{
				this.group = group;
				this.self = self;
				this.ability = ability;
			}

			Target PickTarget(World world, CPos cell, MouseInput input)
			{
				if (!self.IsInWorld || !ability.Available ||
					(!ability.Info.CanTargetShroud && !self.Owner.Shroud.IsExplored(cell)))
					return Target.Invalid;

				foreach (var entry in world.ScreenMap.ActorsAtMouse(input))
				{
					var actor = entry.Actor;
					if (world.FogObscures(actor))
						continue;

					var target = Target.FromActor(actor);
					if (ability.CanTarget(self, target))
						return target;
				}

				return Target.Invalid;
			}

			protected override IEnumerable<Order> OrderInner(World world, CPos cell, int2 worldPixel, MouseInput input)
			{
				if (input.Button == Game.Settings.Game.ResolveCancelButton(MouseActionType.SupportPower))
				{
					world.CancelInputMode();
					yield break;
				}

				var target = PickTarget(world, cell, input);
				if (target.Type == TargetType.Invalid)
					yield break;

				var queued = input.Modifiers.HasModifier(Modifiers.Shift);
				var selected = GeneralsPickerGroup.Chosen(world.Selection.Actors, group).Where(a => a != self && !a.IsDead && a.Owner == self.Owner).ToArray();
				world.CancelInputMode();
				yield return new Order(AttackOrder, self, target, queued);
				foreach (var actor in selected)
					foreach (var peer in actor.TraitsImplementing<GeneralsTargetedAttackAbility>())
						if (actor.IsInWorld && peer.Info.Type == ability.Info.Type && peer.Available && peer.CanTarget(actor, target))
							yield return new Order(AttackOrder, actor, target, queued);
			}

			protected override void SelectionChanged(World world, IEnumerable<Actor> selected)
			{
				if (!selected.Contains(self))
					world.CancelInputMode();
			}

			protected override void Tick(World world)
			{
				if (!self.IsInWorld || !ability.Enabled)
					world.CancelInputMode();
			}

			protected override IEnumerable<IRenderable> Render(WorldRenderer wr, World world) => Array.Empty<IRenderable>();

			protected override IEnumerable<IRenderable> RenderAboveShroud(WorldRenderer wr, World world) => Array.Empty<IRenderable>();

			protected override IEnumerable<IRenderable> RenderAnnotations(WorldRenderer wr, World world)
			{
				if (self.IsInWorld && self.Owner == world.LocalPlayer && ability.MaxRange() != WDist.Zero)
					yield return new RangeCircleAnnotationRenderable(self.CenterPosition, ability.MaxRange(),
						0, ability.Info.CircleColor, 1, Color.FromArgb(96, Color.Black), 3);
			}

			protected override string GetCursor(World world, CPos cell, int2 worldPixel, MouseInput input) =>
				PickTarget(world, cell, input).Type == TargetType.Invalid ? ability.Info.TargetBlockedCursor : ability.Info.TargetCursor;
		}
	}
}
