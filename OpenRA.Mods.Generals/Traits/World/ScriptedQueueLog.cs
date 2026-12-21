#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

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
	[Desc("Used only by a test map's rules. Every Interval ticks it writes to debug.log, for each production queue the named player owns (on the player actor and on buildings), the queue type,",
		"how many items are buildable, and each queued item with its progress, done and paused state, plus the player's cash. It shows what a bot's queues are doing when the bot stops",
		"producing. It does nothing in any other map.")]
	public class ScriptedQueueLogInfo : TraitInfo
	{
		[Desc("Internal name of the player to log.")]
		public readonly string Player = "BotGLA";

		[Desc("Ticks between log lines.")]
		public readonly int Interval = 150;

		[Desc("Stop logging after this many ticks.")]
		public readonly int Until = 1500;

		[Desc("Also write the name of every buildable item of each queue (one line per queue).")]
		public readonly bool ListItems = false;

		public override object Create(ActorInitializer init) { return new ScriptedQueueLog(this); }
	}

	public class ScriptedQueueLog : ITick
	{
		readonly ScriptedQueueLogInfo info;
		int ticks;

		public ScriptedQueueLog(ScriptedQueueLogInfo info)
		{
			this.info = info;
		}

		void ITick.Tick(Actor self)
		{
			ticks++;
			if (ticks % info.Interval != 0 || ticks > info.Until)
				return;

			var world = self.World;
			var player = world.Players.FirstOrDefault(p => p.InternalName == info.Player);
			if (player == null)
			{
				Log.Write("debug", "ScriptedQueueLog: no player " + info.Player);
				return;
			}

			var cash = player.PlayerActor.TraitOrDefault<PlayerResources>();
			Log.Write("debug", "ScriptedQueueLog: tick " + ticks + " " + info.Player + " cash " + (cash == null ? -1 : cash.GetCashAndResources()) + " actors " + world.Actors.Count(a => a.Owner == player && !a.IsDead && a.IsInWorld));
			foreach (var q in world.ActorsWithTrait<ProductionQueue>().Where(x => x.Actor.Owner == player))
			{
				var queue = q.Trait;
				var items = queue.AllQueued().Select(i => i.Item + " " + (i.Done ? "done" : "building") + (i.Paused ? " PAUSED" : "") + " remaining " + i.RemainingTime).ToArray();
				Log.Write("debug", "ScriptedQueueLog: tick " + ticks + "   " + q.Actor.Info.Name + " queue " + queue.Info.Type + " buildable " + queue.BuildableItems().Count() + " enabled " + queue.Enabled
					+ " queued [" + string.Join("; ", items) + "]");
				if (info.ListItems)
					Log.Write("debug", "ScriptedQueueLog: items " + info.Player + " " + q.Actor.Info.Name + " " + queue.Info.Type + " [" + string.Join(", ", queue.BuildableItems().Select(i => i.Name).OrderBy(n => n)) + "]");
			}
		}
	}
}
