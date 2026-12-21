#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System;
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Used only by a test map's rules. After Delay ticks it queues one Item at the named player's production queue (the order the build button sends),",
		"then every LogEvery ticks writes to debug.log where the actors named in Watch are, so a test can read when a unit was built and where it left the factory.",
		"After RunTicks ticks it quits the game. It does nothing in any other map.")]
	public class ScriptedProductionInfo : TraitInfo
	{
		[Desc("Internal name of the player that builds.")]
		public readonly string Player = "Human";

		[Desc("The actor type to build.")]
		public readonly string Item = "";

		[Desc("Ticks after the world loads before the item is queued.")]
		public readonly int Delay = 60;

		[Desc("If not (0,0): when the item is finished, place it at this cell (the PlaceBuilding order a click on the map sends).")]
		public readonly CPos PlaceAt = CPos.Zero;

		[Desc("If above 0: before the item is queued, the producing building's rally point is set on the exit cell of its Exit@N (N from 1), so the engine's nearest-exit choice picks that exit",
			"(Production.SelectExit uses a random exit when no rally point is set). A62: one film per airfield parking place.")]
		public readonly int RallyExit = 0;

		[Desc("Write a log line every this many ticks.")]
		public readonly int LogEvery = 15;

		[Desc("Quit after this many ticks.")]
		public readonly int RunTicks = 900;

		[Desc("Actor type names to report (position).")]
		public readonly string[] Watch = Array.Empty<string>();

		public override object Create(ActorInitializer init) { return new ScriptedProduction(this); }
	}

	public class ScriptedProduction : ITick
	{
		readonly ScriptedProductionInfo info;
		int ticks;
		ProductionQueue placeQueue;
		bool placed;

		public ScriptedProduction(ScriptedProductionInfo info)
		{
			this.info = info;
		}

		void ITick.Tick(Actor self)
		{
			ticks++;
			var world = self.World;

			if (ticks == info.Delay)
			{
				var player = world.Players.FirstOrDefault(p => p.InternalName == info.Player);
				if (player == null)
				{
					Log.Write("debug", "ScriptedProduction: no player " + info.Player);
				}
				else
				{
					// The queue can sit on the player actor or on the factory itself, and may be disabled by a lobby option: list every one the player has.
					var candidates = world.ActorsWithTrait<ProductionQueue>().Where(x => x.Actor.Owner == player).ToList();
					foreach (var c in candidates)
						Log.Write("debug", "ScriptedProduction: queue " + c.Trait.Info.Type + " on " + c.Actor.Info.Name + " enabled=" + c.Trait.Enabled + " buildable=" + string.Join(",", c.Trait.BuildableItems().Select(i => i.Name)));

					var match = candidates.FirstOrDefault(c => c.Trait.Enabled && c.Trait.BuildableItems().Any(i => i.Name == info.Item));
					if (match.Actor == null)
					{
						Log.Write("debug", "ScriptedProduction: no enabled queue can build " + info.Item + " for " + info.Player);
					}
					else
					{
						Log.Write("debug", "ScriptedProduction: tick " + ticks + " queueing " + info.Item + " in " + match.Trait.Info.Type + " on " + match.Actor.Info.Name);
						if (info.RallyExit > 0)
						{
							var exits = match.Actor.TraitsImplementing<Exit>().ToList();
							var rally = match.Actor.TraitOrDefault<RallyPoint>();
							if (rally != null && info.RallyExit <= exits.Count)
							{
								var cell = match.Actor.Location + exits[info.RallyExit - 1].Info.ExitCell;
								rally.Path = new System.Collections.Generic.List<CPos> { cell };
								Log.Write("debug", "ScriptedProduction: rally point set on the exit cell of Exit " + info.RallyExit + " (" + cell + ")");
							}
							else
								Log.Write("debug", "ScriptedProduction: RallyExit " + info.RallyExit + " not usable (exits " + exits.Count + ", rally point " + (rally != null) + ")");
						}

						world.IssueOrder(Order.StartProduction(match.Actor, info.Item, 1));
						placeQueue = match.Trait;
					}
				}
			}

			if (!placed && placeQueue != null && info.PlaceAt != CPos.Zero && placeQueue.AllQueued().Any(i => i.Item == info.Item && i.Done))
			{
				placed = true;
				var player = placeQueue.Actor.Owner;
				Log.Write("debug", "ScriptedProduction: tick " + ticks + " placing " + info.Item + " at " + info.PlaceAt);
				world.IssueOrder(new Order("PlaceBuilding", player.PlayerActor, Target.FromCell(world, info.PlaceAt), false)
				{
					TargetString = info.Item,
					ExtraLocation = new CPos(0, 0),
					ExtraData = placeQueue.Actor.ActorID,
					SuppressVisualFeedback = true
				});
			}

			if (ticks >= info.Delay && ticks % info.LogEvery == 0)
			{
				foreach (var a in world.Actors.Where(x => !x.IsDead && info.Watch.Contains(x.Info.Name)))
					Log.Write("debug", "ScriptedProduction: tick " + ticks + " " + a.Info.Name + " id " + a.ActorID + " at " + a.Location);
			}

			if (ticks >= info.RunTicks)
				Game.Exit();
		}
	}
}
