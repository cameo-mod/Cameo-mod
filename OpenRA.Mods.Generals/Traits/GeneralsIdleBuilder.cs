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

using System.Collections.Generic;
using System.Linq;
using OpenRA.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	/// <summary>The decisions of an idle builder, apart from the game.</summary>
	public static class GeneralsIdleBuilderRules
	{
		/// <summary>A unit goes looking once it has had nothing to do for more than idleTicks ticks.</summary>
		public static bool Due(int idle, int idleTicks)
		{
			return idle > idleTicks;
		}

		/// <summary>A unit told to hold its place does not walk off. A unit without a stance can.</summary>
		public static bool MayWalk(UnitStance? stance)
		{
			return stance == null || stance == UnitStance.AttackAnything;
		}

		/// <summary>How far an idle unit looks, in world units: the computer player's units look farther.</summary>
		public static int Range(int range, int botPercent, bool bot)
		{
			return bot ? range * botPercent / 100 : range;
		}

		/// <summary>A building is mended when it is the unit's own player's, damaged, standing and not being sold.</summary>
		public static bool Mendable(bool own, bool building, int hp, int maxHP, bool underConstructionOrSelling)
		{
			return own && building && hp > 0 && hp < maxHP && !underConstructionOrSelling;
		}

		/// <summary>The index of the nearest candidate that was not done already, the lower id on a tie; -1 when there is none.</summary>
		public static int Nearest(IReadOnlyList<(long DistanceSquared, uint Id)> candidates, ISet<uint> done)
		{
			var best = -1;
			for (var i = 0; i < candidates.Count; i++)
			{
				var c = candidates[i];
				if (done.Contains(c.Id))
					continue;

				if (best < 0 || c.DistanceSquared < candidates[best].DistanceSquared
					|| (c.DistanceSquared == candidates[best].DistanceSquared && c.Id < candidates[best].Id))
					best = i;
			}

			return best;
		}
	}

	[Desc("Zero Hour's idle builder (DozerAIUpdate.cpp 1111-1143; BoredTime 5000 ms and BoredRange 150: GLAInfantry.ini 3758-3759, AmericaVehicle.ini 1740-1741,",
		"ChinaVehicle.ini 2232-2233): a unit with nothing to do first mends the nearest damaged building of its own player within Range (findObjectToRepair, 868-926;",
		"ActionManager.cpp canRepairObject), and only with none to mend goes to the nearest enemy or neutral mine it can see and disarms it, then the next one close by",
		"(findMine, 932-953; Weapon.ini 4626-4665: within 5 units, ContinueAttackRange 100). The computer player's units look twice as far (AIData.ini 60).")]
	public class GeneralsIdleBuilderInfo : ConditionalTraitInfo, Requires<IMoveInfo>
	{
		[Desc("Ticks with nothing to do before the unit looks around (BoredTime 5000 ms at 30 ticks a second).")]
		public readonly int IdleTicks = 150;

		[Desc("Distance within which an idle unit finds a building or a mine (BoredRange 150).")]
		public readonly WDist Range = new(5120);

		[Desc("Percent of Range the computer player's units look within (AIDozerBoredRadiusModifier 2.0).")]
		public readonly int BotRangePercent = 200;

		[Desc("Percent of a building's full health restored every RepairInterval ticks, by a unit that has no weapon that mends it (retail 2 percent a second).")]
		public readonly int RepairPercent = 1;

		[Desc("Ticks between two repair steps.")]
		public readonly int RepairInterval = 15;

		[Desc("Distance from the mine just cleared within which the next one is taken at once (ContinueAttackRange 100).")]
		public readonly WDist NextRange = new(3413);

		[Desc("Distance from the building or mine the unit works from: beside it, not on it.")]
		public readonly WDist Reach = new(1536);

		[Desc("Ticks beside the mine before Condition is granted. The mine goes 30 ticks after that, so a Worker (PreAttackDelay 1000 ms) needs 0 and a Dozer (1200 ms) 6.")]
		public readonly int DisarmTicks = 0;

		[Desc("External condition granted to the mine that disarms it.")]
		public readonly string Condition = "trap-neutralized";

		[Desc("Write a line to debug.log for each thing an idle unit starts and ends.")]
		public readonly bool Debug = false;

		public override object Create(ActorInitializer init) { return new GeneralsIdleBuilder(this); }
	}

	public class GeneralsIdleBuilder : ConditionalTrait<GeneralsIdleBuilderInfo>, ITick, ISync
	{
		AutoTarget autoTarget;
		AttackBase[] attacks;
		GrantConditionOnDeploy[] deploys;
		[VerifySync]
		int idle;

		public GeneralsIdleBuilder(GeneralsIdleBuilderInfo info)
			: base(info) { }

		protected override void Created(Actor self)
		{
			autoTarget = self.TraitOrDefault<AutoTarget>();
			attacks = self.TraitsImplementing<AttackBase>().ToArray();
			deploys = self.TraitsImplementing<GrantConditionOnDeploy>().ToArray();
			base.Created(self);
		}

		static void Say(Actor self, GeneralsIdleBuilderInfo info, string what)
		{
			if (info.Debug)
				Log.Write("debug", "GeneralsIdleBuilder: tick " + self.World.WorldTick + " " + self.Info.Name + " " + self.ActorID + " " + what);
		}

		void ITick.Tick(Actor self)
		{
			// building, gathering, repairing, moving and attacking are all activities; a deployed unit is working where it stands
			if (IsTraitDisabled || !self.IsInWorld || !self.IsIdle || deploys.Any(d => d.DeployState != DeployState.Undeployed))
			{
				idle = 0;
				return;
			}

			if (!GeneralsIdleBuilderRules.Due(++idle, Info.IdleTicks))
				return;

			// looked at once per waiting period, so an idle unit does not search every tick
			idle = 0;
			if (!GeneralsIdleBuilderRules.MayWalk(autoTarget?.Stance))
				return;

			var range = new WDist(GeneralsIdleBuilderRules.Range(Info.Range.Length, Info.BotRangePercent, self.Owner.IsBot));
			var building = FindBuilding(self, range);
			if (building != null)
			{
				var target = Target.FromActor(building);
				Say(self, Info, "mends " + building.Info.Name + " " + building.ActorID);
				var attack = attacks.FirstOrDefault(a => !a.IsTraitDisabled && !a.IsTraitPaused && a.HasAnyValidWeapons(target));
				self.QueueActivity(attack != null
					? attack.GetAttackActivity(self, AttackSource.Default, target, true, false)
					: new Mend(self, Info, building));
				return;
			}

			var done = new HashSet<uint>();
			var mine = FindMine(self, Info, self.CenterPosition, range, done, true);
			if (mine != null)
				self.QueueActivity(new DisarmMine(self, Info, mine, done, true));
			else
				Say(self, Info, "finds nothing to do");
		}

		// a building still being built or being sold cannot be sold, which is how it is told apart
		static bool Unfinished(Actor building)
		{
			var sellable = building.TraitOrDefault<Sellable>();
			return (sellable != null && sellable.IsTraitDisabled) || building.CurrentActivity?.GetType().Name == "Sell";
		}

		static bool CanMend(Actor self, Actor building)
		{
			if (building.IsDead || !building.IsInWorld)
				return false;

			var health = building.TraitOrDefault<IHealth>();
			return health != null && GeneralsIdleBuilderRules.Mendable(building.Owner == self.Owner, building.Info.HasTraitInfo<BuildingInfo>(),
				health.HP, health.MaxHP, Unfinished(building));
		}

		// our buildings cover more cells than retail's, so the reach is measured to a building's edge: retail's 150 units from the center of
		// a building about 50 units in radius leaves two thirds of the range beyond the wall
		static int EdgeDistance(Actor self, Actor building)
		{
			var shapes = building.TraitsImplementing<HitShape>().Where(h => !h.IsTraitDisabled).ToArray();
			return shapes.Length == 0 ? (building.CenterPosition - self.CenterPosition).HorizontalLength
				: shapes.Min(h => h.DistanceFromEdge(building, self.CenterPosition).Length);
		}

		static Actor FindBuilding(Actor self, WDist range)
		{
			var reach = range.Length * 2 / 3;
			var found = self.World.FindActorsInCircle(self.CenterPosition, new WDist(range.Length + 8192))
				.Where(a => a != self && CanMend(self, a) && EdgeDistance(self, a) <= reach).ToArray();
			var at = GeneralsIdleBuilderRules.Nearest(
				found.Select(a => { long d = EdgeDistance(self, a); return (d * d, a.ActorID); }).ToArray(), new HashSet<uint>());
			return at < 0 ? null : found[at];
		}

		// seenOnly: an idle unit goes only for mines its player sees; an ordered clearance takes every mine at the picked spot, as retail's
		static bool CanDisarm(Actor self, Actor mine, bool seenOnly)
		{
			return !mine.IsDead && mine.IsInWorld && mine.Info.HasTraitInfo<MineInfo>()
				&& !self.Owner.IsAlliedWith(mine.Owner) && (!seenOnly || mine.CanBeViewedByPlayer(self.Owner));
		}

		internal static Actor FindMine(Actor self, GeneralsIdleBuilderInfo info, WPos around, WDist range, ISet<uint> done, bool seenOnly)
		{
			var found = self.World.FindActorsInCircle(around, range)
				.Where(a => CanDisarm(self, a, seenOnly)
					&& a.TraitsImplementing<ExternalCondition>().Any(c => c.Info.Condition == info.Condition && c.CanGrantCondition(self)))
				.ToArray();
			var at = GeneralsIdleBuilderRules.Nearest(found.Select(a => ((a.CenterPosition - self.CenterPosition).HorizontalLengthSquared, a.ActorID)).ToArray(), done);
			return at < 0 ? null : found[at];
		}

		// beside the footprint is close enough: a large building has no open cell near its middle
		static bool Beside(Actor self, in Target target, WDist reach)
		{
			return target.IsInRange(self.CenterPosition, reach) || OpenRA.Mods.Common.Util.AdjacentCells(self.World, target).Contains(self.Location);
		}

		sealed class Mend : Activity
		{
			const int Tries = 3;

			readonly GeneralsIdleBuilderInfo info;
			readonly Actor building;
			readonly IMove move;
			int tries;
			int waited;

			public Mend(Actor self, GeneralsIdleBuilderInfo info, Actor building)
			{
				this.info = info;
				this.building = building;
				move = self.Trait<IMove>();
			}

			public override bool Tick(Actor self)
			{
				if (IsCanceling || !CanMend(self, building))
				{
					Say(self, info, "stops mending " + building.ActorID + (IsCanceling ? ": another order" : ": done"));
					return true;
				}

				var target = Target.FromActor(building);
				if (!Beside(self, target, info.Reach))
				{
					if (++tries > Tries)
						return true;

					QueueChild(move.MoveToTarget(self, target));
					return false;
				}

				if (++waited < info.RepairInterval)
					return false;

				waited = 0;
				var amount = (int)(building.Trait<IHealth>().MaxHP * (long)info.RepairPercent / 100);
				building.InflictDamage(self, new Damage(-amount));
				return false;
			}
		}

		internal sealed class DisarmMine : Activity
		{
			const int Tries = 3;

			readonly GeneralsIdleBuilderInfo info;
			readonly Actor mine;
			readonly HashSet<uint> done;
			readonly IMove move;
			readonly bool seenOnly;
			int tries;
			int waited;

			public DisarmMine(Actor self, GeneralsIdleBuilderInfo info, Actor mine, HashSet<uint> done, bool seenOnly)
			{
				this.info = info;
				this.mine = mine;
				this.done = done;
				this.seenOnly = seenOnly;
				move = self.Trait<IMove>();
			}

			public override bool Tick(Actor self)
			{
				if (IsCanceling || !CanDisarm(self, mine, seenOnly))
					return true;

				var target = Target.FromActor(mine);
				if (!target.IsInRange(self.CenterPosition, info.Reach))
				{
					// a mine that cannot be reached is left
					if (++tries > Tries)
						return true;

					QueueChild(move.MoveWithinRange(target, info.Reach));
					return false;
				}

				if (waited++ < info.DisarmTicks)
					return false;

				var condition = mine.TraitsImplementing<ExternalCondition>()
					.FirstOrDefault(c => c.Info.Condition == info.Condition && c.CanGrantCondition(self));
				condition?.GrantCondition(mine, self);
				Say(self, info, "disarms " + mine.Info.Name + " " + mine.ActorID);
				done.Add(mine.ActorID);

				var next = FindMine(self, info, mine.CenterPosition, info.NextRange, done, seenOnly);
				if (next != null)
					Queue(new DisarmMine(self, info, next, done, seenOnly));

				return true;
			}
		}
	}
}
