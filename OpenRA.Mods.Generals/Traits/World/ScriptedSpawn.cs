#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System;
using System.Linq;
using OpenRA.Primitives;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Used only by a test map's rules. Creates the actors in Actors (owner from Owners, cell from Cells, same index) one after another, Interval ticks apart starting at Delay,",
		"as the game creates a building that has just been placed, so its construction site (make) animation plays. After RunTicks ticks it quits the game. It does nothing in any other map.")]
	public class ScriptedSpawnInfo : TraitInfo
	{
		[Desc("Actor types to create.")]
		public readonly string[] Actors = Array.Empty<string>();

		[Desc("Internal player names, one per actor.")]
		public readonly string[] Owners = Array.Empty<string>();

		[Desc("Cells, one per actor.")]
		public readonly CPos[] Cells = Array.Empty<CPos>();

		[Desc("Ticks after the world loads before the first one.")]
		public readonly int Delay = 40;

		[Desc("Ticks between two.")]
		public readonly int Interval = 28;

		[Desc("Quit after this many ticks.")]
		public readonly int RunTicks = 900;

		public override object Create(ActorInitializer init) { return new ScriptedSpawn(this); }
	}

	public class ScriptedSpawn : ITick
	{
		readonly ScriptedSpawnInfo info;
		int ticks;

		public ScriptedSpawn(ScriptedSpawnInfo info)
		{
			this.info = info;
		}

		void ITick.Tick(Actor self)
		{
			ticks++;
			var world = self.World;
			var rel = ticks - info.Delay;
			if (rel >= 0 && rel % info.Interval == 0)
			{
				var i = rel / info.Interval;
				if (i < info.Actors.Length)
				{
					var player = world.Players.FirstOrDefault(p => p.InternalName == info.Owners[i]);
					if (player == null)
						Log.Write("debug", "ScriptedSpawn: no player " + info.Owners[i]);
					else
					{
						Log.Write("debug", "ScriptedSpawn: tick " + ticks + " " + info.Actors[i] + " at " + info.Cells[i]);
						world.CreateActor(true, info.Actors[i], new TypeDictionary { new OwnerInit(player), new LocationInit(info.Cells[i]) });
					}
				}
			}

			if (ticks >= info.RunTicks)
				Game.Exit();
		}
	}
}
