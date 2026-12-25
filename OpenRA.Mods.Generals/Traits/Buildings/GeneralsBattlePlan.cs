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

using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	public enum BattlePlanPhase { Idle, Unpacking, Active, Packing }

	public enum BattlePlanEvent { None, Started, Ended }

	// Retail BattlePlanUpdate::update: a plan unpacks, is in force, packs up when another one is asked for, and only then the next one unpacks
	public sealed class BattlePlanMachine
	{
		readonly int unpackTicks;
		readonly int packTicks;
		int remaining;

		public BattlePlanPhase Phase { get; private set; }
		public string Current { get; private set; }
		public string Desired { get; private set; }

		public BattlePlanMachine(int unpackTicks, int packTicks)
		{
			this.unpackTicks = unpackTicks;
			this.packTicks = packTicks;
		}

		public void Choose(string plan) { Desired = plan; }

		/// <summary>One tick. Started: Current is now in force. Ended: Current is no longer in force and starts packing.</summary>
		public BattlePlanEvent Tick()
		{
			switch (Phase)
			{
				case BattlePlanPhase.Idle:
					if (Desired != null)
					{
						Current = Desired;
						Phase = BattlePlanPhase.Unpacking;
						remaining = unpackTicks;
					}

					break;
				case BattlePlanPhase.Unpacking:
					if (--remaining <= 0)
					{
						Phase = BattlePlanPhase.Active;
						return BattlePlanEvent.Started;
					}

					break;
				case BattlePlanPhase.Active:
					if (Desired != Current)
					{
						Phase = BattlePlanPhase.Packing;
						remaining = packTicks;
						return BattlePlanEvent.Ended;
					}

					break;
				case BattlePlanPhase.Packing:
					if (--remaining <= 0)
					{
						Phase = BattlePlanPhase.Idle;
						Current = null;
					}

					break;
			}

			return BattlePlanEvent.None;
		}
	}

	[Desc("Retail's Strategy Center battle plans. Producing one of the Plans items asks for that plan: the center packs the old one up, unpacks the new",
		"one and has the plan's condition while it is in force, so the plan ends with the center. Dropping a plan freezes the owner's troops.",
		"A human player's item is used up, so any plan can be asked for again. A bot keeps its first pick: its item stays and a new center takes it up again.")]
	public class GeneralsBattlePlanInfo : TraitInfo
	{
		[FieldLoader.Require]
		[ActorReference(dictionaryReference: LintDictionaryReference.Keys)]
		[Desc("Produced item to the condition this actor has while that plan is in force.")]
		public readonly FrozenDictionary<string, string> Plans = null;

		[GrantedConditionReference]
		public IEnumerable<string> LinterPlanConditions => Plans.Values;

		[Desc("Retail *PlanAnimationTime 7000 ms.")]
		public readonly int UnpackTicks = 175;

		[Desc("Ticks it takes to pack up a battle plan before another can start.")]
		public readonly int PackTicks = 175;

		[Desc("Retail BattlePlanChangeParalyzeTime 5000 ms.")]
		public readonly int ParalyzeTicks = 125;

		[Desc("External condition given to the owner's troops while they are frozen.")]
		public readonly string ParalyzeCondition = "planparalyzed";

		[ActorReference]
		[Desc("Retail leaves dozers and drones out.")]
		public readonly FrozenSet<string> ParalyzeImmune = FrozenSet<string>.Empty;

		public override object Create(ActorInitializer init) { return new GeneralsBattlePlan(this); }
	}

	public class GeneralsBattlePlan : INotifyProduction, ITick
	{
		readonly GeneralsBattlePlanInfo info;
		readonly BattlePlanMachine machine;
		int token = Actor.InvalidConditionToken;
		int lookAgain;

		public GeneralsBattlePlan(GeneralsBattlePlanInfo info)
		{
			this.info = info;
			machine = new BattlePlanMachine(info.UnpackTicks, info.PackTicks);
		}

		void INotifyProduction.UnitProduced(Actor self, Actor other, CPos exit)
		{
			if (!info.Plans.ContainsKey(other.Info.Name))
				return;

			if (self.Owner.IsBot)
			{
				if (machine.Desired == null)
					machine.Choose(other.Info.Name);

				return;
			}

			machine.Choose(other.Info.Name);
			self.World.AddFrameEndTask(_ =>
			{
				if (!other.Disposed)
					other.Dispose();
			});
		}

		void ITick.Tick(Actor self)
		{
			// a bot's pick outlives the center it was made at
			if (machine.Desired == null && self.Owner.IsBot && --lookAgain <= 0)
			{
				lookAgain = 25;
				var kept = self.World.Actors.Where(a => a.Owner == self.Owner && !a.Disposed && info.Plans.ContainsKey(a.Info.Name))
					.OrderBy(a => a.ActorID).FirstOrDefault();
				if (kept != null)
					machine.Choose(kept.Info.Name);
			}

			var change = machine.Tick();
			if (change == BattlePlanEvent.Started)
				token = self.GrantCondition(info.Plans[machine.Current]);
			else if (change == BattlePlanEvent.Ended)
			{
				token = self.RevokeCondition(token);
				Freeze(self);
			}
		}

		void Freeze(Actor self)
		{
			foreach (var a in self.World.ActorsHavingTrait<ExternalCondition>().ToList())
			{
				if (a.Owner != self.Owner || !a.IsInWorld || a.IsDead || info.ParalyzeImmune.Contains(a.Info.Name))
					continue;

				a.TraitsImplementing<ExternalCondition>()
					.FirstOrDefault(c => c.Info.Condition == info.ParalyzeCondition && c.CanGrantCondition(self))
					?.GrantCondition(a, self, info.ParalyzeTicks);
			}
		}
	}
}
