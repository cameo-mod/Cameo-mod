#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Cnc.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	// The original's skirmish scripts give Command_DisguiseAsVehicle to the computer's bomb trucks (SkirmishScripts.scb).
	[TraitLocation(SystemActors.Player)]
	[Desc("A bot disguises each of its undisguised bomb trucks as the nearest enemy vehicle it can see, so that the enemy takes it for their own.")]
	public sealed class GeneralsDisguiseBotModuleInfo : ConditionalTraitInfo
	{
		[Desc("Actor types the bot disguises.")]
		[ActorReference]
		public readonly HashSet<string> TruckTypes = new() { "gla_bombtruck" };

		[Desc("Ticks between looks for undisguised trucks.")]
		public readonly int ScanTicks = 100;

		[Desc("A truck whose attack target is within this many reveal distances is left alone: it would change back and forth there.")]
		public readonly int RevealDistancesFromTarget = 2;

		public override object Create(ActorInitializer init) { return new GeneralsDisguiseBotModule(init.Self, this); }
	}

	public sealed class GeneralsDisguiseBotModule : ConditionalTrait<GeneralsDisguiseBotModuleInfo>, IBotTick
	{
		readonly World world;
		readonly Player player;
		int ticks;

		public GeneralsDisguiseBotModule(Actor self, GeneralsDisguiseBotModuleInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
		}

		void IBotTick.BotTick(IBot bot)
		{
			if (--ticks > 0)
				return;

			ticks = Info.ScanTicks;
			var trucks = world.ActorsHavingTrait<GeneralsDisguise>()
				.Where(a => a.Owner == player && !a.IsDead && a.IsInWorld && Info.TruckTypes.Contains(a.Info.Name) && !a.Trait<Disguise>().Disguised)
				.ToArray();
			if (trucks.Length == 0)
				return;

			foreach (var truck in trucks)
			{
				var disguise = truck.Trait<GeneralsDisguise>();
				if (disguise.Changing || disguise.Held || disguise.TargetWithin(truck, (long)disguise.RevealDistance.Length * Info.RevealDistancesFromTarget)
					|| disguise.Detected(truck, true))
					continue;

				var target = world.Actors
					.Where(a => !a.IsDead && a.IsInWorld && player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy
						&& a.CanBeViewedByPlayer(player) && disguise.CanCopy(truck, a))
					.ClosestToIgnoringPath(truck);
				if (target != null)
					bot.QueueOrder(new Order(GeneralsDisguise.OrderID, truck, Target.FromActor(target), false));
			}
		}
	}
}
