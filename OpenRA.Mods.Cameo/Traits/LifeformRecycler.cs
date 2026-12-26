using System.Collections.Generic;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[Desc("Lets an owned Scrin infantry unit recycle itself at an active lifeform recycling plant for its full Valued.Cost.")]
	public class RecycleLifeformInfo : TraitInfo, Requires<ValuedInfo>, Requires<IMoveInfo>, Requires<IHealthInfo>
	{
		[CursorReference]
		[Desc("Cursor to display over an eligible lifeform recycling plant.")]
		public readonly string Cursor = "enter";

		[VoiceReference]
		[Desc("Voice phrase to play when ordering the unit to recycle.")]
		public readonly string Voice = "Action";

		[Desc("Color to use for the target line.")]
		public readonly Color TargetLineColor = Color.Yellow;

		public override object Create(ActorInitializer init) => new RecycleLifeform(this);
	}

	[Desc("Marks an active actor as a valid lifeform recycling plant.")]
	public class LifeformRecyclerInfo : ConditionalTraitInfo, Requires<BuildingInfo>
	{
		public override object Create(ActorInitializer init) => new LifeformRecycler(this);
	}

	public sealed class LifeformRecycler : ConditionalTrait<LifeformRecyclerInfo>
	{
		public LifeformRecycler(LifeformRecyclerInfo info)
			: base(info) { }
	}

	public sealed class RecycleLifeform : IIssueOrder, IResolveOrder, IOrderVoice
	{
		const string RecycleOrder = "RecycleLifeform";
		readonly RecycleLifeformInfo info;
		readonly IOrderTargeter targeter;
		bool recycled;

		public RecycleLifeform(RecycleLifeformInfo info)
		{
			this.info = info;
			targeter = new RecycleLifeformOrderTargeter(info);
		}

		public IEnumerable<IOrderTargeter> Orders
		{
			get { yield return targeter; }
		}

		public Order IssueOrder(Actor self, IOrderTargeter order, in Target target, bool queued)
		{
			if (order.OrderID != RecycleOrder)
				return null;

			return new Order(order.OrderID, self, target, queued);
		}

		public void ResolveOrder(Actor self, Order order)
		{
			if (order.OrderString != RecycleOrder || order.Target.Type != TargetType.Actor || !CanRecycle(self, order.Target.Actor))
				return;

			self.QueueActivity(order.Queued, new RecycleLifeformActivity(self, order.Target, info.TargetLineColor));
			self.ShowTargetLines();
		}

		public string VoicePhraseForOrder(Actor self, Order order)
		{
			return order.OrderString == RecycleOrder ? info.Voice : null;
		}

		internal bool TryBeginRecycle(Actor self, Actor recycler)
		{
			if (recycled || !CanRecycle(self, recycler))
				return false;

			recycled = true;
			return true;
		}

		static bool CanRecycle(Actor self, Actor recycler)
		{
			if (self == null || recycler == null || !self.IsInWorld || self.IsDead || self.WillDispose ||
				!recycler.IsInWorld || recycler.IsDead || recycler.WillDispose || self.Owner != recycler.Owner ||
				self.TraitOrDefault<RecycleLifeform>() == null)
				return false;

			var plant = recycler.TraitOrDefault<LifeformRecycler>();
			return plant != null && !plant.IsTraitDisabled;
		}

		sealed class RecycleLifeformOrderTargeter : UnitOrderTargeter
		{
			public RecycleLifeformOrderTargeter(RecycleLifeformInfo info)
				: base(RecycleOrder, 5, info.Cursor, false, true) { }

			public override bool CanTargetActor(Actor self, Actor target, TargetModifiers modifiers, ref string cursor)
			{
				return CanRecycle(self, target);
			}

			// The recycler's power/disabled conditions are not available on a FrozenActor.
			// Hide the order cue until its current state can be checked on the live actor.
			public override bool CanTargetFrozenActor(Actor self, FrozenActor target, TargetModifiers modifiers, ref string cursor)
			{
				return false;
			}
		}
	}

	sealed class RecycleLifeformActivity : Enter
	{
		public RecycleLifeformActivity(Actor self, in Target target, Color? targetLineColor)
			: base(self, target, targetLineColor) { }

		protected override void OnEnterComplete(Actor self, Actor targetActor)
		{
			var recycler = self.TraitOrDefault<RecycleLifeform>();
			var cost = self.Info.TraitInfo<ValuedInfo>().Cost;
			if (cost <= 0 || recycler == null || !recycler.TryBeginRecycle(self, targetActor))
				return;

			var credited = targetActor.Owner.PlayerActor.Trait<PlayerResources>().ChangeCash(cost);
			if (credited > 0 && self.Owner.IsAlliedWith(self.World.RenderPlayer))
				self.World.AddFrameEndTask(w => w.Add(new FloatingText(targetActor.CenterPosition,
					targetActor.OwnerColor(), FloatingText.FormatCashTick(credited), 30)));

			self.Dispose();
		}
	}
}
